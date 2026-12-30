using MultiMic.Core;

namespace MultiMic.Engine;

/// <summary>The long-running engine: audio, hotkeys and the pipe the UI talks to.</summary>
public sealed class EngineService : IDisposable
{
    private readonly string _settingsPath;
    private readonly Lock _settingsGate = new();
    private Settings _settings; // in use now, which may include the profile of an app
    private Settings _saved;
    private volatile string? _profileApp;
    private volatile bool _watchMics, _openMics;
    private volatile string? _spoilsMusic;
    private readonly AiDownloader _ai;
    private readonly OwnMic _ownMic = new();
    private readonly Speakers _speakers = new();
    private bool _wasOpen, _ownStarted;
    private readonly long _startedAt = Environment.TickCount64;
    private long _ownMutedSince;
    private volatile bool _hindiInstalled, _notesInstalled;
    private volatile MicProblem? _problem;
    private readonly Dictionary<string, long> _faultySince = [];
    private string? _mutedMic;
    private long _mutedLookAt, _mutedSince;
    private readonly MicManager _mics;
    private readonly VoiceStage _voice = new(voice => new VoiceProcess(voice));
    private readonly VoicePipeline _pipeline;
    private readonly TranslateStage _translate;
    private readonly NoteTaker _notes;
    private volatile float[]? _registered;
    private readonly string _voicePath;
    private volatile VoiceFile? _voiceFile;
    private readonly SampleStore _samples;
    private readonly MicHostClient _virtualMic = new();
    private readonly Sidetone _sidetone = new();
    private readonly RawInput _input = new();
    private readonly HotkeyTracker _hotkeys = new();
    private readonly List<SaidInfo> _said = []; // in memory only, for corrections
    private int _saidId;
    private readonly Learned _learned;
    private readonly NameList _names;
    private readonly string _learnedPath;
    private readonly CameraSwitch _camera = new();
    private readonly CameraFeeder _cameraFeeder;
    private volatile bool _cameraOff;
    private volatile int _cameraAsk;
    private readonly PipeServer _pipe;
    private readonly Lazy<MicUsage> _usage = new(() => new MicUsage());
    private readonly AppMuter _appMuter;
    private readonly ManualResetEventSlim _quit = new();

    public static int Run(string settingsPath, bool startMuted, int? tray = null)
    {
        using var single = new Mutex(true, @"Local\MultiMic.Engine", out bool first);
        if (!first) return 2; // another engine is already serving
        using var service = new EngineService(settingsPath, startMuted);
        if (tray is { } id) TrayGuard.Watch(id, service._quit.WaitHandle);
        service._quit.Wait();
        return 0;
    }

    private EngineService(string settingsPath, bool startMuted)
    {
        _settingsPath = settingsPath;
        Log.ToFile(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settingsPath))!, "log.txt"));
        Log.Write("Engine started");
        _settings = _saved = Settings.Load(settingsPath);
        _cameraFeeder = new CameraFeeder(_settings.CameraOff);
        Speakers.Folder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settingsPath))!, "rooms");
        _cameraOff = _settings.CameraOff || CameraSwitch.IsOff;
        if (_settings.CameraOff) ThreadPool.QueueUserWorkItem(_ => _camera.Set(true)); // Windows turns devices on again when the PC starts
        _ai = new AiDownloader(() => TranslateFolder, PartsChanged);
        _hindiInstalled = Translator.HindiInstalled(TranslateFolder);
        _notesInstalled = Translator.Installed(TranslateFolder);
        _learnedPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settingsPath))!, "learned.bin");
        _learned = new Learned(LoadSecret<Correction[]>(_learnedPath));
        string namesPath = Path.Combine(Path.GetDirectoryName(_learnedPath)!, "names.bin");
        _names = new NameList(LoadSecret<Dictionary<string, int>>(namesPath));
        _translate = new TranslateStage(() => new Translator(TranslateFolder, _registered!, () => _samples!.Newest(5), _voicePath + (SpeakHindi ? ".hi" : ".ai"), SpeakHindi) { BeConfident = () => _settings.TranslateConfident, Names = () => _settings.Names, Learned = _learned, KnownNames = _names, NamesChanged = () => SaveSecret(namesPath, _names.All), Judged = scores => { if (_settings.CleanSamples) _samples!.Clean(scores); }, NewSamples = () => _settings.CollectVoice ? _samples!.Named(40) : [] }) { Report = Log.Write, Spoken = RememberSaid };
        _pipeline = new VoicePipeline(RnNoise.TryCreate, _voice, _translate);
        // Not in Documents: that folder is often synchronised to OneDrive, and notes must stay on this PC.
        _notes = new NoteTaker(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "MultiMic Notes"),
            Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settingsPath))!, "notes waiting"), () => TranslateFolder)
        {
            Daily = _settings.TakeNotes,
        };
        _pipeline.Heard = _notes.Hear;
        _voicePath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settingsPath))!, "voice.bin");
        _registered = VoiceStore.Load(_voicePath);
        _voice.SetVoice(_registered);
        ApplyTranslate();
        _voice.On = _settings.VoiceOnly;
        _samples = new SampleStore(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settingsPath))!, "voice samples"), _settings.SampleLimitMb);
        _voice.Sampled += clip => ThreadPool.QueueUserWorkItem(_ => _samples.Save(clip));
        _voice.Registered += voice => ThreadPool.QueueUserWorkItem(_ => SaveVoice(voice));
        _mics = new MicManager(_settings.UseBluetoothMics, _settings.IgnoredMics);
        _pipeline.Mute.Mode = _settings.Mode;
        _pipeline.Mute.Muted = startMuted;
        _pipeline.Volume = _settings.VolumePercent / 100f;
        ApplyNoise();
        _pipeline.EvenLevel = _settings.EvenLevel;
        _sidetone.Volume = _settings.SidetonePercent / 100f;
        _sidetone.On = _settings.Sidetone;

        _hotkeys.TogglePressed += () => { if (_pipeline.Mute.Mode == TalkMode.Toggle) _pipeline.Mute.ToggleMute(); }; // the same key is held to speak otherwise
        _hotkeys.ModePressed += () => ThreadPool.QueueUserWorkItem(_ => SetMode(_settings.Mode == TalkMode.Toggle ? TalkMode.PushToTalk : TalkMode.Toggle));
        _hotkeys.CameraPressed += () => ThreadPool.QueueUserWorkItem(_ => SetCamera(!_cameraOff));
        _hotkeys.TalkChanged += _pipeline.Mute.SetTalkKey;
        _input.Key += (key, down) => { lock (_hotkeys) _hotkeys.OnKey(key, down); };
        ApplyHotkeys();
        FreeOldMutes(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settingsPath))!, "muted-apps.json"));
        _appMuter = new AppMuter(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settingsPath))!, "muted-mics.json"), _usage, _settings.MuteAllApps && (startMuted || _settings.Mode == TalkMode.PushToTalk));

        foreach (string part in _settings.WantedParts) _ai.Get(part);
        _pipe = new PipeServer(Handle);
        new Thread(AudioLoop) { IsBackground = true, Name = "Audio", Priority = ThreadPriority.Highest }.Start();
        new Thread(StateLoop) { IsBackground = true, Name = "State" }.Start();
        new Thread(ProfileLoop) { IsBackground = true, Name = "Profiles" }.Start();
    }

    private void CloseVoiceFile()
    {
        _voiceFile?.Dispose();
        _voiceFile = null;
    }

    private string TranslateFolder
    {
        get
        {
            if (_settings.TranslateFolder != "") return _settings.TranslateFolder;
            // While developing it lies next to the source code.
            for (DirectoryInfo? d = new(AppContext.BaseDirectory); d is not null; d = d.Parent)
                foreach (string name in new[] { "translation-cuda", "translation" }) // the NVIDIA programs answer up to 0.2 s sooner
                    if (Translator.Installed(Path.Combine(d.FullName, name))) return Path.Combine(d.FullName, name);
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MultiMic", "translation");
        }
    }

    private bool SpeakHindi => _settings.FluentHindi && Translator.HindiInstalled(TranslateFolder);

    private void ApplyTranslate() =>
        _translate.On = _settings is { Translate: true, TranslateAccepted: true } && _registered is not null && (SpeakHindi || Translator.EnglishInstalled(TranslateFolder));

    private TranslateStatus TranslateState => !_settings.Translate ? TranslateStatus.Off
        : !_translate.On ? TranslateStatus.Missing : _translate.Failed ? TranslateStatus.Failed : _translate.Active ? TranslateStatus.Ready : TranslateStatus.Loading;

    private void SaveVoice(float[] voice)
    {
        _registered = voice;
        try { File.Delete(_voicePath + ".ai"); File.Delete(_voicePath + ".ai.tried"); File.Delete(_voicePath + ".hi"); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write(ex.Message); }
        try { VoiceStore.Save(_voicePath, voice); }
        catch (Exception ex) { Log.Write($"Cannot save the registered voice: {ex.Message}"); }
    }

    /// <summary>An earlier version muted single apps, which could leave a mic muted for good.</summary>
    private void FreeOldMutes(string path)
    {
        if (!File.Exists(path)) return;
        try
        {
            string[] mics = [.. (System.Text.Json.JsonSerializer.Deserialize<string[]>(File.ReadAllText(path)) ?? []).Select(k => k.Split('|')[^1])];
            using var devices = new NAudio.CoreAudioApi.MMDeviceEnumerator();
            foreach (var device in devices.EnumerateAudioEndPoints(NAudio.CoreAudioApi.DataFlow.Capture, NAudio.CoreAudioApi.DeviceState.Active))
                using (device) if (mics.Contains(MicPolicy.StableName(device.FriendlyName))) device.AudioEndpointVolume.Mute = false;
            File.Delete(path);
        }
        catch (Exception ex) { Log.Write($"Old mutes: {ex.Message}"); }
    }

    private void RememberSaid(string heard, string english)
    {
        lock (_said)
        {
            _said.Insert(0, new SaidInfo(++_saidId, heard, english));
            if (_said.Count > 30) _said.RemoveAt(30);
        }
    }

    /// <summary>What was learned about the user, encrypted like the voice.</summary>
    private static T? LoadSecret<T>(string path) where T : class
    {
        try { if (File.Exists(path)) return System.Text.Json.JsonSerializer.Deserialize<T>(VoiceStore.Unprotect(File.ReadAllBytes(path))); }
        catch (Exception ex) { Log.Write($"{Path.GetFileName(path)} cannot be read: {ex.Message}"); }
        return null;
    }

    private static void SaveSecret<T>(string path, T value)
    {
        try
        {
            File.WriteAllBytes(path + ".tmp", VoiceStore.Protect(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(value)));
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception ex) { Log.Write($"{Path.GetFileName(path)} cannot be saved: {ex.Message}"); }
    }

    private void SetMode(TalkMode mode)
    {
        if (mode == _pipeline.Mute.Mode) return;
        // A closed mic stays closed until the key is pressed; in push-to-talk only the key decides.
        _pipeline.Mute.Muted = mode == TalkMode.Toggle;
        _pipeline.Mute.Mode = mode;
        Change(s => s with { Mode = mode });
    }

    private void SetCamera(bool off)
    {
        // With MultiMic Camera installed, black there is enough; the real cameras are only turned off when that was set up too.
        if (!_camera.Allowed && !CameraFeeder.Installed) { _cameraAsk++; return; }
        _cameraFeeder.Off = off; // first, so that apps with MultiMic Camera get black instead of an error
        Change(s => s with { CameraOff = off });
        _cameraOff = off;
        if (off && CameraFeeder.Installed) _cameraFeeder.WaitReleased();
        if (off != _settings.CameraOff) return; // changed again meanwhile
        _camera.Set(off);
        _cameraOff = _settings.CameraOff || CameraSwitch.IsOff;
    }

    private void Ignore(string name, bool ignore)
    {
        name = MicPolicy.StableName(name);
        Change(s => s with { IgnoredMics = ignore ? [.. s.IgnoredMics.Append(name).Distinct()] : [.. s.IgnoredMics.Where(n => n != name)] });
        _mics.Ignored = _settings.IgnoredMics;
    }

    private void UseBluetooth(bool on)
    {
        Change(s => s with { UseBluetoothMics = on });
        _mics.UseBluetooth = on;
    }

    private void ApplyNoise() => _pipeline.Noise.Level = _settings.NoiseOn ? _settings.NoiseStrength : NoiseLevel.Off;

    private void ApplyHotkeys()
    {
        lock (_hotkeys)
        {
            _hotkeys.Toggle = Hotkey.TryParse(_settings.ToggleHotkey, out Hotkey toggle) ? toggle : null;
            _hotkeys.Talk = _hotkeys.Toggle;
            _hotkeys.Mode = Hotkey.TryParse(_settings.ModeHotkey, out Hotkey mode) ? mode : null;
            _hotkeys.Camera = Hotkey.TryParse(_settings.CameraHotkey, out Hotkey camera) ? camera : null;
        }
        ApplyListening();
    }

    private void ApplyListening()
    {
        _input.Listen(keyboard: true, mouse: _hotkeys.Mode is { IsMouse: true } || _hotkeys.Toggle is { IsMouse: true } || _hotkeys.Camera is { IsMouse: true });
    }

    /// <summary>Produces the voice in real time and hands it to the virtual mic, silence included.</summary>
    private void AudioLoop()
    {
        using var clock = new AudioClock();
        var frame = new float[AudioFormat.FrameSamples];
        string? lastLive = null;
        bool waking = false;
        while (!_quit.IsSet)
        {
            clock.WaitNext();
            if (_virtualMic.Streaming && !_mics.Needed && !waking)
            {
                waking = true;
                ThreadPool.QueueUserWorkItem(_ => { _mics.Needed = true; Volatile.Write(ref waking, false); });
            }
            _pipeline.Selector.WornId = _mics.WornId;
            _pipeline.Noise.Needed = _voice.Needed = _virtualMic.Streaming || _sidetone.Device is not null || _notes.Listening;
            try { _pipeline.ProduceFrame(_mics.Mics, frame); }
            catch (Exception ex)
            {
                Array.Clear(frame);
                Log.Write($"Audio frame failed: {ex}");
            }
            if (_pipeline.Selector.ActiveId is { } live && live != lastLive)
            {
                // Levels only, to understand a wrong or late choice afterwards.
                MicCapture[] now = [.. _mics.Mics];
                ThreadPool.QueueUserWorkItem(_ => Log.Write("Mic: " + string.Join(", ", now.Select(m => $"{(m.Id == live ? "NOW " : "")}{MicPolicy.StableName(m.Name)} {m.Stats.RmsDb:F0} dB, {m.Stats.SnrDb:F0} over noise"))));
                lastLive = live;
            }
            // Muted, or the talk key is up: apps that record straight from a mic hear nothing either.
            _appMuter.MuteAll = _settings.MuteAllApps && (_pipeline.Mute.Muted || _pipeline.Mute.Mode == TalkMode.PushToTalk && !_pipeline.Open);
            _virtualMic.Push(frame);
            _sidetone.Push(frame);
        }
    }

    private void StateLoop()
    {
        string sent = "";
        long echoAt = 0, recordedAt = -5000, cameraAt = 0, restAt = Environment.TickCount64 + 12_000;
        while (!_quit.Wait(50))
        {
            try
            {
                _problem = FindProblem();
                if (Environment.TickCount64 - cameraAt > 1000) (_cameraOff, cameraAt) = (_settings.CameraOff || CameraSwitch.IsOff, Environment.TickCount64);
                bool recording = _virtualMic.Streaming || _sidetone.On || _voice.Watching || _openMics || _notes.Listening || _voice.Step is VoiceStep.Recording or VoiceStep.Checking;
                if (recording) recordedAt = Environment.TickCount64;
                // Unmuting, or holding the key, says "hear me now".
                bool open = _pipeline.Open;
                if (open && !_wasOpen && _ownStarted) ThreadPool.QueueUserWorkItem(_ => _ownMic.Unmute("the user unmuted"));
                _wasOpen = open;
                if (Environment.TickCount64 - recordedAt < 5000) _mics.Needed = true;
                else if (!_virtualMic.Streaming && _mics.Needed) { _mics.Needed = false; restAt = Environment.TickCount64 + 3000; }
                if (restAt != 0 && Environment.TickCount64 > restAt) { restAt = 0; if (!_mics.Needed) WindowsSession.GiveBackMemory(); } // apps close and reopen mics
                _speakers.Set(_settings.EchoOff && _mics.Needed);
                if (Environment.TickCount64 - echoAt > 20_000)
                {
                    echoAt = Environment.TickCount64;
                    foreach (MicCapture m in _mics.Mics)
                        if (m.EchoReport() is { Seconds: > 1 } heard) Log.Write($"Echo: {m.Name} heard the speakers alone for {heard.Seconds:F0} s, {heard.Db:F0} dB taken out, found again {heard.Found} times");
                }
                lock (_hotkeys) _hotkeys.ReleaseStale(RawInput.IsDown);
                // Only beside the translation, which it improves: alone it would cost more memory than all the rest.
                _voice.Collecting = _settings.CollectVoice && _translate.On && !_pipeline.Mute.Muted && !_samples.Full; // muted means nothing is recorded
                string line = PipeServer.ToLine(CurrentState());
                if (line == sent) continue;
                sent = line;
                _pipe.Broadcast(line);
            }
            catch (Exception ex) { Log.Write($"State: {ex.Message}"); }
        }
    }

    /// <summary>Puts the settings of an app into use while it records from MultiMic.</summary>
    private void ProfileLoop()
    {
        long seenAt = 0;
        int round = 0;
        while (!_quit.Wait(1000))
        {
            try
            {
                if (++round % 5 == 0) FindMusicSpoiler();
                if (_saved.Profiles.Length == 0 && _profileApp is null) continue;
                IReadOnlySet<string> apps = new HashSet<string>();
                if (_virtualMic.Streaming)
                    lock (_usage)
                    {
                        apps = _usage.Value.ReadOurs(quick: true);
                        if (apps.Count == 0) apps = _usage.Value.ReadOurs(quick: false); // the mic may be new
                    }
                string? app = _saved.ProfileOf(_profileApp) is not null && apps.Contains(_profileApp!) ? _profileApp
                    : _saved.Profiles.FirstOrDefault(p => apps.Contains(p.App))?.App;
                if (app is not null) seenAt = Environment.TickCount64;
                else if (_saved.ProfileOf(_profileApp) is not null && Environment.TickCount64 - seenAt < 5000) continue; // apps close and reopen mics
                if (app == _profileApp) continue;
                lock (_settingsGate)
                {
                    _profileApp = app;
                    _settings = _saved.ProfileOf(app) is { } profile ? _saved.With(profile) : _saved;
                }
                Log.Write(app is null ? "Usual settings again" : $"Settings of {app} in use");
                ApplyProfile();
            }
            catch (Exception ex) { Log.Write($"Profiles: {ex.Message}"); }
        }
    }

    /// <summary>Only the app itself can let go of that mic; the user is told which one it is.</summary>
    private void FindMusicSpoiler()
    {
        IReadOnlySet<string> bluetooth = _mics.Bluetooth;
        if (bluetooth.Count == 0) { _spoilsMusic = null; return; }
        lock (_usage) _spoilsMusic = _usage.Value.Read().FirstOrDefault(u => bluetooth.Contains(MicPolicy.StableName(u.Device)) && u.Active && !u.App.StartsWith("MultiMic", StringComparison.OrdinalIgnoreCase))?.App;
    }

    private void ApplyProfile()
    {
        if (_pipeline.Mute.Mode != _settings.Mode) _pipeline.Mute.Mode = _settings.Mode;
        ApplyListening();
        ApplyNoise();
        _pipeline.EvenLevel = _settings.EvenLevel;
        _voice.On = _settings.VoiceOnly && _voice.HasVoice;
        ApplyTranslate();
    }

    /// <summary>A mic that has crackled for five seconds, or a worn one that does not hear its wearer.</summary>
    private MicProblem? FindProblem()
    {
        IReadOnlyList<MicCapture> mics = _mics.Mics;
        foreach (string gone in _faultySince.Keys.Where(id => !mics.Any(m => m.Id == id)).ToList()) _faultySince.Remove(gone);
        MicProblem? found = null;
        foreach (MicCapture mic in mics)
        {
            if (!mic.Stats.IsFaulty) _faultySince.Remove(mic.Id);
            else if (!_faultySince.TryAdd(mic.Id, Environment.TickCount64) && Environment.TickCount64 - _faultySince[mic.Id] > 5000)
                found ??= new MicProblem(MicPolicy.StableName(mic.Name), MicTrouble.Crackles);
            if (mic.Id == _pipeline.Selector.WornId && _pipeline.Selector.WornIsDeaf) found ??= new MicProblem(MicPolicy.StableName(mic.Name), MicTrouble.Deaf);
        }
        // Read once a second. Not while the global mute does it, nor just after.
        long now = Environment.TickCount64;
        if (now - _mutedLookAt > 1000)
        {
            _mutedLookAt = now;
            bool settled = !_appMuter.Holding, unheard = _pipeline.Open && _ownMic.Muted == true;
            // Left over from an earlier time: at the start it is simply opened.
            if (unheard && !_ownStarted) { _ownMic.Unmute("at the start"); unheard = false; }
            _ownStarted |= _virtualMic.Connected && now - _startedAt > 8000;
            _ownMutedSince = !unheard ? 0 : _ownMutedSince == 0 ? now : _ownMutedSince;
            _mutedMic = settled ? mics.FirstOrDefault(m => !m.Paused && m.MutedInWindows) is { } silent ? MicPolicy.StableName(silent.Name) : null : null;
            _mutedSince = _mutedMic is null ? now : _mutedSince;
        }
        if (_ownMutedSince != 0 && now - _ownMutedSince > 2500) return new MicProblem("MicPilot", MicTrouble.OwnMuted);
        if (_mutedMic is not null && now - _mutedSince > 2500) found ??= new MicProblem(_mutedMic, MicTrouble.Muted);
        return found;
    }

    private EngineState CurrentState() => new()
    {
        Mics = _mics.All,
        UseBluetoothMics = _mics.UseBluetooth,
        ActiveId = _pipeline.Selector.ActiveId,
        ForcedId = _pipeline.Selector.ForcedId,
        Idle = !_mics.Needed,
        SpoilsMusic = _spoilsMusic,
        Mode = _pipeline.Mute.Mode,
        Muted = _pipeline.Mute.Muted,
        Open = _pipeline.Open,
        VolumePercent = _settings.VolumePercent,
        ToggleHotkey = _settings.ToggleHotkey,
        ModeHotkey = _settings.ModeHotkey,
        CameraHotkey = _settings.CameraHotkey,
        CameraOff = _cameraOff,
        CameraAllowed = _camera.Allowed || CameraFeeder.Installed,
        CameraEverywhere = _camera.Allowed,
        CameraFailed = _camera.Failed,
        CameraBusy = _camera.Busy,
        CameraAsk = _cameraAsk,
        NoiseOn = _settings.NoiseOn,
        NoiseStrength = _settings.NoiseStrength,
        MuteAllApps = _settings.MuteAllApps,
        Sidetone = _sidetone.On,
        EvenLevel = _settings.EvenLevel,
        SidetonePercent = _settings.SidetonePercent,
        SidetoneDevice = _sidetone.Device,
        VoiceOnly = _voice.On,
        VoiceRegistered = _voice.HasVoice,
        CollectVoice = _settings.CollectVoice,
        Translate = TranslateState,
        TranslateAccepted = _settings.TranslateAccepted,
        TranslateConfident = _settings.TranslateConfident,
        FluentHindi = _settings.FluentHindi,
        HindiInstalled = _hindiInstalled,
        NotesInstalled = _notesInstalled,
        AiParts = _ai.Parts,
        Names = _settings.Names,
        LearnedCount = _learned.All.Length,
        TakeNotes = _notes.Daily,
        MeetingNotes = _notes.Meeting,
        NotesBusy = _notes.Busy,
        NotesFolder = _notes.Folder,
        NotesFinished = _notes.Finished,
        SampleCount = _samples.Count,
        SampleMb = _samples.Megabytes,
        SampleLimitMb = _settings.SampleLimitMb,
        CleanSamples = _settings.CleanSamples,
        SampleFolder = _samples.Folder,
        VoiceFailed = _voice.On && _voice.Failed,
        VoiceStep = _voiceFile?.Step ?? _voice.Step,
        VoiceProgress = _voiceFile?.Progress ?? _voice.Progress,
        VoiceProblem = _voiceFile?.Problem,
        HeardDb = _voice.Watching ? (int)_voice.HeardDb : 0,
        PassedDb = _voice.Watching ? (int)_voice.PassedDb : 0,
        SpeakingWhileMuted = _pipeline.SpeakingWhileMuted,
        VirtualMic = _virtualMic.Connected,
        MuteSound = _settings.MuteSound,
        MicMessages = _settings.MicMessages,
        EchoOff = _settings.EchoOff,
        HearsSpeakers = _mics.Mics.FirstOrDefault(m => m.Id == _pipeline.Selector.ActiveId)?.HearsSpeakers == true,
        CameraSize = _settings.CameraSize,
        CameraRate = _settings.CameraRate,
        Look = _settings.Look,
        Problem = _problem,
        Meters = _watchMics ? [.. _mics.Mics.Select(m => new MicMeter(m.Id, (int)m.Stats.RmsDb))] : null,
        ProfileApps = [.. _settings.Profiles.Select(p => p.App)],
        ProfileActive = _profileApp,
    };

    /// <summary>Runs one UI command and returns the state to reply with.</summary>
    private EngineState Handle(Command command)
    {
        switch (command.Name)
        {
            case Command.ToggleMute:
                _pipeline.Mute.ToggleMute();
                break;
            case Command.Mode when Enum.TryParse(command.Value, out TalkMode mode) && Enum.IsDefined(mode):
                SetMode(mode);
                break;
            case Command.Volume when int.TryParse(command.Value, out int volume):
                volume = Math.Clamp(volume, 0, 150);
                _pipeline.Volume = volume / 100f;
                Change(s => s with { VolumePercent = volume });
                break;
            case Command.ToggleHotkey when Hotkey.TryParse(command.Value, out _):
                Change(s => s with { ToggleHotkey = command.Value! });
                ApplyHotkeys();
                break;
            case Command.ModeHotkey when Hotkey.TryParse(command.Value, out _):
                Change(s => s with { ModeHotkey = command.Value! });
                ApplyHotkeys();
                break;
            case Command.CameraHotkey when Hotkey.TryParse(command.Value, out _):
                Change(s => s with { CameraHotkey = command.Value! });
                ApplyHotkeys();
                break;
            case Command.Camera when bool.TryParse(command.Value, out bool off):
                ThreadPool.QueueUserWorkItem(_ => SetCamera(off));
                break;
            case Command.CameraRecheck:
                _camera.Recheck();
                break;
            case Command.NoiseOn when bool.TryParse(command.Value, out bool on):
                Change(s => s with { NoiseOn = on });
                ApplyNoise();
                break;
            case Command.NoiseStrength when Enum.TryParse(command.Value, out NoiseLevel strength) && Enum.IsDefined(strength) && strength != NoiseLevel.Off:
                Change(s => s with { NoiseStrength = strength, NoiseOn = true });
                ApplyNoise();
                break;
            case Command.VoiceOnly when bool.TryParse(command.Value, out bool only) && (!only || _voice.HasVoice):
                _voice.On = only;
                Change(s => s with { VoiceOnly = only });
                break;
            case Command.VoiceFile when !string.IsNullOrEmpty(command.Value):
                CloseVoiceFile();
                _voice.CancelRegistration();
                _voiceFile = new VoiceFile(command.Value, voice => { _voice.SetVoice(voice); SaveVoice(voice); });
                break;
            case Command.Confident when bool.TryParse(command.Value, out bool confident):
                Change(s => s with { TranslateConfident = confident });
                break;
            case Command.FluentHindi when bool.TryParse(command.Value, out bool hindi):
                Change(s => s with { FluentHindi = hindi });
                _translate.Restart();
                break;
            case Command.Said:
                lock (_said) return CurrentState() with { Said = [.. _said] };
            case Command.Correct when command.Value?.Split('\n', 2) is [var which, var meant] && int.TryParse(which, out int id):
                lock (_said) if (_said.FirstOrDefault(s => s.Id == id) is { } wrong) _learned.Add(wrong.Heard, meant);
                SaveSecret(_learnedPath, _learned.All);
                break;
            case Command.CleanSamples when bool.TryParse(command.Value, out bool clean):
                Change(s => s with { CleanSamples = clean });
                break;
            case Command.SampleLimit when int.TryParse(command.Value, out int limit) && limit >= 0:
                Change(s => s with { SampleLimitMb = limit });
                _samples.LimitMb = limit;
                break;
            case Command.ForgetLearned:
                _learned.Clear();
                SaveSecret(_learnedPath, _learned.All);
                break;
            case Command.Names:
                string names = string.Join(' ', (command.Value ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                Change(s => s with { Names = names[..Math.Min(300, names.Length)] });
                break;
            case Command.TakeNotes when bool.TryParse(command.Value, out bool notes) && (!notes || Translator.Installed(TranslateFolder)):
                Change(s => s with { TakeNotes = notes });
                _notes.Daily = notes;
                break;
            case Command.MeetingNotes when bool.TryParse(command.Value, out bool meeting) && (!meeting || Translator.Installed(TranslateFolder)):
                if (meeting) _notes.StartMeeting(); else _notes.EndMeeting();
                break;
            case Command.Translate when command.Value is "on" or "accept" or "off":
                Change(s => s with { Translate = command.Value != "off", TranslateAccepted = s.TranslateAccepted || command.Value == "accept" });
                ApplyTranslate();
                if (command.Value == "off") lock (_said) _said.Clear();
                break;
            case Command.CollectVoice when bool.TryParse(command.Value, out bool collect) && (!collect || _voice.HasVoice):
                _samples.Recount();
                Change(s => s with { CollectVoice = collect });
                break;
            case Command.VoiceRegister:
                CloseVoiceFile();
                _voice.Register();
                break;
            case Command.VoiceCancel:
                CloseVoiceFile();
                _voice.CancelRegistration();
                break;
            case Command.VoiceWatch:
                _voice.Watching = command.Value == bool.TrueString;
                break;
            case Command.VoiceDelete:
                CloseVoiceFile();
                _voice.CancelRegistration();
                _voice.On = false;
                _voice.SetVoice(null);
                Change(s => s with { VoiceOnly = false, CollectVoice = false, Translate = false });
                _registered = null;
                ApplyTranslate();
                try { File.Delete(_voicePath); File.Delete(_voicePath + ".ai"); File.Delete(_voicePath + ".ai.tried"); File.Delete(_voicePath + ".hi"); }
                catch (Exception ex) { Log.Write($"Cannot delete the registered voice: {ex.Message}"); }
                break;
            case Command.EvenLevel when bool.TryParse(command.Value, out bool even):
                Change(s => s with { EvenLevel = even });
                _pipeline.EvenLevel = even;
                break;
            case Command.Sidetone when bool.TryParse(command.Value, out bool hear):
                Change(s => s with { Sidetone = hear });
                _sidetone.On = hear;
                break;
            case Command.SidetoneVolume when int.TryParse(command.Value, out int percent):
                percent = Math.Clamp(percent, 0, 100);
                Change(s => s with { SidetonePercent = percent });
                _sidetone.Volume = percent / 100f;
                break;
            case Command.MuteAllApps when bool.TryParse(command.Value, out bool all):
                Change(s => s with { MuteAllApps = all });
                break;
            case Command.Bluetooth when bool.TryParse(command.Value, out bool bluetooth):
                UseBluetooth(bluetooth);
                break;
            case Command.Force:
                if (_mics.All.FirstOrDefault(m => m.Id == command.Value && m.Use == MicUse.Ignored) is { } wanted) Ignore(wanted.Name, false);
                // Picking a mic by hand is a clear wish to be heard by it.
                if (!_appMuter.Holding && _mics.Mics.FirstOrDefault(m => m.Id == command.Value) is { MutedInWindows: true } silent) silent.MutedInWindows = false;
                // Picking a Bluetooth mic is a clear wish to use it.
                if (_mics.All.Any(m => m.Id == command.Value && m.Use == MicUse.BluetoothOff)) UseBluetooth(true);
                _pipeline.Selector.ForcedId = string.IsNullOrEmpty(command.Value) ? null : command.Value;
                break;
            case Command.Look when Enum.TryParse(command.Value, out LookChoice look) && Enum.IsDefined(look):
                Change(s => s with { Look = look });
                break;
            case Command.MicMessages when bool.TryParse(command.Value, out bool tell):
                Change(s => s with { MicMessages = tell });
                break;
            case Command.GetPart when command.Value is { } part:
                _ai.Get(part);
                break;
            case Command.StopPart when command.Value is { } part:
                _ai.Cancel(part);
                break;
            case Command.CameraPicture when CameraMode.Parse(command.Value) is { } picture:
                Change(s => s with { CameraSize = picture.Width == 0 ? "" : $"{picture.Width}x{picture.Height}", CameraRate = picture.Rate });
                CameraMode.Choose(picture);
                break;
            case Command.EchoOff when bool.TryParse(command.Value, out bool echo):
                Change(s => s with { EchoOff = echo });
                break;
            case Command.MuteSound when bool.TryParse(command.Value, out bool tick):
                Change(s => s with { MuteSound = tick });
                break;
            case Command.IgnoreMic or Command.UseMic:
                if (_mics.All.FirstOrDefault(m => m.Id == command.Value) is { } chosen) Ignore(chosen.Name, command.Name == Command.IgnoreMic);
                if (command.Name == Command.IgnoreMic && _pipeline.Selector.ForcedId == command.Value) _pipeline.Selector.ForcedId = null;
                break;
            case Command.WatchMics:
                _watchMics = command.Value is "True" or "Open";
                _openMics = command.Value == "Open"; // also when no app records
                break;
            case Command.ProfileSave when !string.IsNullOrWhiteSpace(command.Value):
                Change(s => s.Remember(s.ToProfile(command.Value)));
                break;
            case Command.ProfileDelete when !string.IsNullOrWhiteSpace(command.Value):
                lock (_settingsGate)
                {
                    bool inUse = string.Equals(_profileApp, command.Value, StringComparison.OrdinalIgnoreCase);
                    if (inUse) { _profileApp = null; _settings = _saved; }
                    Change(s => s.Forget(command.Value));
                    if (inUse) ApplyProfile();
                }
                break;
            case Command.Apps:
                return CurrentState() with { Apps = ReadApps() };
            case Command.MuteApp or Command.UnmuteApp when !string.IsNullOrEmpty(command.Value):
                bool mute = command.Name == Command.MuteApp;
                bool alone;
                lock (_usage) alone = _usage.Value.SetMuted(command.Value, mute);
                Log.Write(alone ? $"{(mute ? "Blocked" : "Allowed")} the mic of {command.Value}" : $"{command.Value} cannot be blocked alone");
                return CurrentState() with { Apps = ReadApps(), CannotBlock = alone ? null : command.Value };
            case Command.Quit:
                _virtualMic.KeepMic = command.Value == Command.KeepMic;
                _quit.Set();
                break;
        }
        return CurrentState();
    }

    private AppInfo[] ReadApps()
    {
        lock (_usage)
            return [.. _usage.Value.Read().GroupBy(u => u.App).Select(g => new AppInfo(g.Key, g.All(u => u.Muted))).OrderBy(a => a.App)];
    }

    private void PartsChanged()
    {
        _hindiInstalled = Translator.HindiInstalled(TranslateFolder);
        _notesInstalled = Translator.Installed(TranslateFolder);
        Change(s => s with { WantedParts = _ai.Wanted });
        ApplyTranslate();
    }

    private void Change(Func<Settings, Settings> change)
    {
        lock (_settingsGate)
        {
            _settings = change(_settings);
            _saved = _profileApp is { } app ? _settings.Unmix(_saved, app) : _settings;
            _settings = _settings with { Profiles = _saved.Profiles };
            try { _saved.Save(_settingsPath); }
            catch (Exception ex) { Log.Write($"Cannot save settings: {ex.Message}"); }
        }
    }

    public void Dispose()
    {
        foreach (MicCapture m in _mics.Mics) Log.Write($"{m.Name}: {m.Frames} frames, ran out {m.Buffer.Starved} times");
        _pipe.Dispose();
        _appMuter.Dispose();
        _cameraFeeder.Dispose();
        _sidetone.Dispose();
        CloseVoiceFile();
        _voice.Stop();
        _translate.Dispose();
        _ai.Dispose();
        _ownMic.Dispose();
        _speakers.Dispose();
        _notes.Dispose();
        _virtualMic.Dispose();
        _input.Dispose();
        _mics.Dispose();
    }
}
