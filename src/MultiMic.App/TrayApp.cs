using Microsoft.Win32;
using MultiMic.Core;
using MultiMic.Engine;

namespace MultiMic.App;

/// <summary>The notification area icon. Holds no audio logic: it shows engine state and sends commands.</summary>
public sealed class TrayApp : ApplicationContext
{
    private const int VolumeStep = 5;

    private readonly NotifyIcon _icon = new();
    private readonly TrayMenu _menu = new();
    private readonly MenuLook _look = new();
    private readonly EngineClient _engine;
    private readonly ShutdownWatch _shutdown = new();
    private readonly RawInput _input = new();
    private readonly System.Windows.Forms.Timer _hoverTimer = new() { Interval = 200 };
    private readonly SynchronizationContext _ui;

    private readonly ToolStripMenuItem _toggle = new("Toggle") { Tag = new Row(RowKind.Choice, "\uE8AB") };
    private readonly ToolStripMenuItem _talk = new("Push-to-talk") { Tag = new Row(RowKind.Choice, "\uE815") };
    private readonly ToolStripMenuItem _settings = new("Open MicPilot") { Tag = new Row(RowKind.Head) };
    private readonly HashSet<string> _toldAbout = [];
    private readonly ToolStripMenuItem _camera = new("Camera off") { Tag = new Row(RowKind.Switch, "\uE722") };
    private readonly ToolStripMenuItem _mute = new("Mute microphone") { Tag = new Row(RowKind.Switch, "\uF781") };
    private readonly ToolStripMenuItem _microphone = new("Microphone") { Tag = new Row(RowKind.More, "\uE720") };
    private readonly ToolStripMenuItem _noise = new("Noise cancellation") { Tag = new Row(RowKind.Switch, "\uE994") };
    private readonly ToolStripMenuItem _voiceOnly = new("Only my voice") { Tag = new Row(RowKind.Switch, "\uE77B") };
    private readonly ToolStripMenuItem _meeting = new("Meeting notes") { Tag = new Row(RowKind.Switch, "\uE70B") };
    private readonly ToolStripMenuItem _translate = new("Hindi to English") { Tag = new Row(RowKind.Switch, "\uE774") };
    private readonly ToolStripMenuItem _hindi = new("Fluent Hindi") { Tag = new Row(RowKind.Switch, "\uE8BD") };

    private EngineState? _state;
    private Point _hover = new(int.MinValue, 0);
    private bool _askingCamera;
    private string? _lastMic;
    private string[] _get = []; // what was ticked in the setup, until the engine is there
    private readonly System.Windows.Forms.Timer _rest = new() { Interval = 8000 }; // a tray icon has nothing to do most of the day
    private int _wheel, _volume = 100;
    private long _volumeSentAt, _warnedAt = -60_000;

    public TrayApp(string? settingsPath, bool startMuted, bool openSettings = false, string[]? get = null)
    {
        _ = _menu.Handle; // makes sure the UI synchronization context exists
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

        _get = get ?? [];
        BuildMenu();
        _icon.ContextMenuStrip = _menu;
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) Send(Command.ToggleMute); };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Middle || _state is not { } state) return;
            TalkMode next = state.Mode == TalkMode.Toggle ? TalkMode.PushToTalk : TalkMode.Toggle;
            Send(Command.Mode, next.ToString());
        };
        _icon.MouseMove += (_, _) => StartHover();
        _hoverTimer.Tick += (_, _) => { if (!OverIcon()) StopHover(); };
        _input.Wheel += delta => _ui.Post(_ => OnWheel(delta), null);
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;

        _engine = new EngineClient(settingsPath, startMuted);
        _engine.StateChanged += s => _ui.Post(_ => Show(s), null);
        _shutdown.Announced += ending => _engine.WindowsEnding = ending;
        _shutdown.Ending += () =>
        {
            // In good order, so that the last words of the notes are kept and no app stays muted.
            _icon.Visible = false;
            Task.Run(_engine.QuitAsync).Wait(1000);
            for (int i = 0; i < 30 && System.Diagnostics.Process.GetProcessesByName("MultiMic.Engine").Length > 0; i++) Thread.Sleep(100);
        };
        Show(null);
        _icon.Visible = true;
        _engine.Start();
        _rest.Tick += (_, _) => { _rest.Stop(); if (!_menu.Visible) WindowsSession.GiveBackMemory(); };
        _rest.Start();
        if (openSettings) OpenWindow();
    }

    private void Send(string command, string? value = null) => _ = _engine.SendAsync(command, value);

    private void BuildMenu()
    {
        _toggle.Click += (_, _) => Send(Command.Mode, nameof(TalkMode.Toggle));
        _talk.Click += (_, _) => Send(Command.Mode, nameof(TalkMode.PushToTalk));
        _mute.Click += (_, _) => Send(Command.ToggleMute);
        _meeting.Click += (_, _) => Send(Command.MeetingNotes, (!_meeting.Checked).ToString());
        _translate.Click += (_, _) => ToggleTranslate();
        _hindi.Click += (_, _) => Send(Command.FluentHindi, (!_hindi.Checked).ToString());
        _noise.Click += (_, _) => Send(Command.NoiseOn, (!_noise.Checked).ToString());
        _voiceOnly.Click += (_, _) => { if (_state?.VoiceRegistered == true) Send(Command.VoiceOnly, (!_voiceOnly.Checked).ToString()); else OpenWindow("voice"); };
        _camera.Click += async (_, _) => await ToggleCameraAsync();
        _settings.Click += (_, _) => OpenWindow();
        var quit = new ToolStripMenuItem("Quit MicPilot") { Tag = new Row(RowKind.Plain, "\uE7E8") };
        quit.Click += async (_, _) => { await _engine.QuitAsync(); ExitThread(); };
        _menu.Items.AddRange([_settings, new ToolStripSeparator(), _mute, _camera, new ToolStripSeparator(), _toggle, _talk, _microphone, new ToolStripSeparator(), _noise, _voiceOnly, _translate, _hindi, _meeting, new ToolStripSeparator(), quit]);
        ((Row)_mute.Tag!).Mark = ((Row)_camera.Tag!).Mark = MenuLook.Muted;
        _look.Dress(_menu);
        _look.Dress((ToolStripDropDownMenu)_microphone.DropDown);

        _menu.Closed += (_, _) => { _rest.Stop(); _rest.Start(); };
        // Ticking something leaves the menu open, so that several things can be changed in one go.
        ToolStripItem[] opensWindow = [_settings, quit];
        ToolStripItem? clicked = null;
        _menu.ItemClicked += (_, e) => clicked = e.ClickedItem;
        _menu.Closing += (_, e) => e.Cancel = e.CloseReason == ToolStripDropDownCloseReason.ItemClicked && !opensWindow.Contains(clicked)
            && !(_state?.VoiceRegistered == false && (clicked == _voiceOnly || clicked == _translate))
            && !(clicked == _translate && _state?.TranslateAccepted == false)
            && !(clicked == _camera && _state is { CameraAllowed: false });
        foreach (ToolStripMenuItem sub in new[] { _microphone })
        {
            sub.DropDown.ItemClicked += (_, _) => clicked = sub;
            sub.DropDown.Closing += (_, e) => e.Cancel = e.CloseReason == ToolStripDropDownCloseReason.ItemClicked;
        }
    }

    private void Show(EngineState? state)
    {
        EngineState? before = _state;
        _state = state;
        // While scrolling, the engine's slightly older volume must not overwrite the newer one.
        if (state is not null && Environment.TickCount64 - _volumeSentAt > 500) _volume = state.VolumePercent;

        if (state is not null && _get.Length > 0) { foreach (string part in _get) Send(Command.GetPart, part); _get = []; }
        TrayStatus status = state switch
        {
            null => TrayStatus.Error,
            { Muted: true } => TrayStatus.Muted,
            { Mode: TalkMode.PushToTalk, Open: false } => TrayStatus.Waiting,
            { Idle: true } => TrayStatus.Live, // green as soon as one may speak, also while no app listens yet
            { ActiveId: null } => TrayStatus.Error,
            _ => TrayStatus.Live,
        };
        _icon.Icon = TrayIcons.Get(status, SystemInformation.SmallIconSize.Width, LightTaskbar());
        UpdateTooltip(status);
        MenuLook.Light = Look.IsLight(state?.Look ?? LookChoice.Windows);
        ((Row)_mute.Tag!).Mark = ((Row)_camera.Tag!).Mark = MenuLook.Muted;
        var head = (Row)_settings.Tag!;
        head.Mark = status switch { TrayStatus.Live => MenuLook.Live, TrayStatus.Waiting => MenuLook.Wait, _ => MenuLook.Muted };
        head.Note = state is null ? "Starting the audio" : status switch
        {
            TrayStatus.Muted => "Muted", TrayStatus.Waiting => $"Hold {state.ToggleHotkey} to speak", TrayStatus.Error => "No microphone found",
            _ => state.Idle ? "On, no app uses a microphone" : "Live, " + Short(state.Mics.FirstOrDefault(m => m.Id == state.ActiveId)?.Name ?? ""),
        };
        if (_menu.Visible) _menu.Invalidate();

        Toast.Light = Look.IsLight(state?.Look ?? LookChoice.Windows);
        _toggle.Checked = state?.Mode == TalkMode.Toggle;
        _talk.Checked = state?.Mode == TalkMode.PushToTalk;
        _mute.Checked = state?.Muted == true;
        foreach (ToolStripMenuItem item in new[] { _toggle, _talk, _mute, _camera, _microphone, _noise, _voiceOnly, _translate, _meeting, _settings }) item.Enabled = state is not null;
        _noise.Checked = state?.NoiseOn == true;
        _meeting.Checked = state?.MeetingNotes == true;
        _meeting.Text = state is { MeetingNotes: false, NotesBusy: true } ? "Writing the notes..." : "Meeting notes";
        if (state?.NotesFinished is { } done && before is not null && before.NotesFinished != done)
            Notify(6000, "Meeting notes are ready", Path.GetFileName(done));
        _hindi.Checked = state?.FluentHindi == true;
        _hindi.Enabled = state is { HindiInstalled: true } && state.Translate != TranslateStatus.Off;
        _translate.Checked = state is not null && state.Translate != TranslateStatus.Off;
        _translate.Text = state is { FluentHindi: true, HindiInstalled: true } ? "Speak for me" : "Hindi to English";
        ((Row)_translate.Tag!).Note = state?.Translate switch
        {
            TranslateStatus.Loading => "loading", TranslateStatus.Failed => "not working", TranslateStatus.Missing => "not installed", _ => "",
        };
        if (state?.Translate != before?.Translate && state?.Translate is TranslateStatus.Failed or TranslateStatus.Missing)
            Notify(5000, "Translation is not working", "Your normal voice is sent.");
        _voiceOnly.Checked = state?.VoiceOnly == true;
        _camera.Checked = state?.CameraOff == true;
        _camera.ShortcutKeyDisplayString = state?.CameraHotkey;
        if (before is not null && state is not null && before.CameraOff != state.CameraOff)
            Notify(2500, state.CameraOff ? "Camera is off" : "Camera is on", state.CameraOff ? "MicPilot Camera shows black." + (state.CameraEverywhere ? "" : " Apps that use the real camera directly still see you.") : "Apps can use the camera again.", state.CameraOff ? ToastKind.Muted : ToastKind.Live);
        if (state?.CameraBusy == true && before?.CameraBusy == false)
            Notify(9000, "An app still uses the real camera", "Turn the video off in that app. Choose \"MicPilot Camera\" there, then Camera off works for it as well.");
        if (state is { CameraFailed: true } && before?.CameraFailed == false)
            Notify(5000, "The camera did not change", $"It is still {(state.CameraOff ? "off" : "on")}. Close the app that uses it and try again.");
        if (before is not null && state is not null && state.CameraAsk > before.CameraAsk) _ui.Post(async _ => await ToggleCameraAsync(), null);
        if (state is { UseBluetoothMics: false, SpoilsMusic: { } spoiler } && before?.SpoilsMusic != spoiler)
            Notify(9000, $"{spoiler} makes your music sound worse", "It uses the microphone of your Bluetooth headphones. Choose \"MicPilot\" as the microphone in it, or close it.");
        if (before is not null && state is not null && before.Mode != state.Mode)
            Notify(1800, state.Mode == TalkMode.Toggle ? "Toggle" : "Push-to-talk", state.Mode == TalkMode.Toggle ? $"Press {state.ToggleHotkey} to unmute and mute." : $"Hold {state.ToggleHotkey} to speak.");
        else if (before is not null && state is not null && before.Muted != state.Muted)
        {
            Notify(1000, state.Muted ? "Muted" : "Live", "", state.Muted ? ToastKind.Muted : ToastKind.Live);
            if (state.MuteSound) MuteSound.Play(state.Muted);
        }
        if (state is { Idle: false, ActiveId: { } mic } && mic != _lastMic)
        {
            // Not for the first one, and not when the same mic comes back after a rest.
            if (_lastMic is not null && state.MicMessages && !state.Muted) Notify(1800, "Microphone changed", Short(state.Mics.FirstOrDefault(m => m.Id == mic)?.Name ?? ""), ToastKind.Live);
            _lastMic = mic;
        }
        foreach (AiPart part in state?.AiParts ?? [])
            if (before?.AiParts.FirstOrDefault(p => p.Name == part.Name) is { } earlier)
            {
                string name = part.Name switch { AiParts.Notes => "Notes", AiParts.English => "Hindi to English", _ => "Fluent Hindi" };
                if (part.Installed && !earlier.Installed) Notify(6000, $"{name}: ready to use", "The AI model is downloaded.", ToastKind.Live);
                else if (part.Problem is { } trouble && earlier.Problem is null) Notify(8000, $"{name}: download stopped", trouble);
            }
        if (state is { Problem: null }) _toldAbout.RemoveWhere(p => p.Contains(nameof(MicTrouble.Muted)) || p.Contains(nameof(MicTrouble.OwnMuted))); // may happen again
        if (state?.Problem is { } problem && _toldAbout.Add($"{problem}"))
            Notify(6000, problem.Name, problem.Kind switch
            {
                MicTrouble.OwnMuted => $"Another app muted the MicPilot mic in Windows, so nobody hears you. Mute and unmute once{(state.ToggleHotkey is { Length: > 0 } k ? $" with {k}" : "")} to open it.",
                MicTrouble.Deaf => "This mic does not hear you, so another one is used. Check its plug and mute button. You can turn it off in Settings.",
                MicTrouble.Muted => "This mic is muted in Windows or by its own button. To turn it on, choose it under Microphone in this menu.",
                _ => "This mic crackles, so another one is used. Check its cable or battery. You can turn it off in Settings.",
            });
        if (state?.CannotBlock is { } app)
            Notify(7000, $"{app} cannot be blocked alone", "Windows would mute the mic for every app, also for your calls. Turn the mic off in that app, or in Windows Settings under Privacy.");
        _toggle.ShortcutKeyDisplayString = state?.ToggleHotkey;
        _talk.ShortcutKeyDisplayString = state?.ToggleHotkey;
        if (state?.VoiceFailed == true && before?.VoiceFailed != true)
            Notify(5000, "Only my voice is not working", "Other voices can be heard for now. MicPilot keeps trying.");
        if (before is null || state is null || before.ActiveId != state.ActiveId || before.ForcedId != state.ForcedId || before.UseBluetoothMics != state.UseBluetoothMics ||
            !before.Mics.SequenceEqual(state.Mics)) FillMicrophones();

        if (state is { SpeakingWhileMuted: true } && Environment.TickCount64 - _warnedAt > 30_000)
        {
            _warnedAt = Environment.TickCount64;
            Notify(3000, "You're muted", "Click the MicPilot icon to unmute.");
        }
    }

    private async Task ToggleCameraAsync()
    {
        if (_state is not { } state || _askingCamera) return;
        bool off = !state.CameraOff;
        if (!state.CameraAllowed)
        {
            _askingCamera = true;
            try
            {
                if (MessageBox.Show("This sets up two things:\n\n1. \"MicPilot Camera\": choose it as the camera in Zoom, Meet, Teams or Discord. Camera off then shows a black picture there, and on brings yours back, without joining again.\n\n" +
                    "2. Camera off also turns the real cameras off for every other app in Windows.\n\nWindows asks for administrator permission, only this once. Set it up?",
                    "MicPilot: camera off", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                if (!await Task.Run(CameraSwitch.Allow))
                {
                    Notify(5000, "Camera off is not set up", "Windows did not give permission. The camera stays as it is.");
                    return;
                }
                await _engine.SendAsync(Command.CameraRecheck);
            }
            finally { _askingCamera = false; }
        }
        Send(Command.Camera, off.ToString());
    }

    private void ToggleTranslate()
    {
        if (_state is not { } state) return;
        if (state.Translate != TranslateStatus.Off) { Send(Command.Translate, "off"); return; }
        if (!state.VoiceRegistered) { OpenWindow("voice"); return; }
        if (!state.TranslateAccepted && MessageBox.Show(
            "What you say in Hindi will be spoken in English by an AI copy of your own voice, about a second later.\n\n" +
            "The people you talk to cannot hear that it is AI. You must tell them yourself.\n\nWill you do that?",
            "MicPilot: translation", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        Send(Command.Translate, state.TranslateAccepted ? "on" : "accept");
    }

    /// <summary>The window is a program of its own, so that its memory is free again once it is closed.</summary>
    private static void OpenWindow(string page = "home")
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "MultiMic.Window.exe"), page) { UseShellExecute = false })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { /* missing file */ }
    }

    private void Notify(int ms, string title, string text, ToastKind kind = ToastKind.Notice)
    {
        Toast.Show(title, text, kind, ms);
        _rest.Stop();
        _rest.Start();
    }

    private void UpdateTooltip(TrayStatus status)
    {
        string mic = _state?.Mics.FirstOrDefault(m => m.Id == _state.ActiveId)?.Name ?? "no microphone";
        string text = _state is null ? "MicPilot: starting audio..." : status switch
        {
            TrayStatus.Muted => $"MicPilot: muted\n{mic}",
            TrayStatus.Waiting => $"MicPilot: hold {_state.ToggleHotkey} to talk",
            TrayStatus.Live when _state.Idle => "MicPilot: on\nNo app uses a mic, so all are closed",
            TrayStatus.Error => "MicPilot: no microphone found",
            _ => $"MicPilot: live, {_volume}%{(_state.MeetingNotes ? ", noting the meeting" : _state.TakeNotes ? ", taking notes" : _state.CollectVoice ? ", collecting voice" : "")}\n{mic}",
        };
        if (_state?.CameraOff == true) text = text.Replace("\n", ", camera off\n");
        _icon.Text = text.Length > 127 ? text[..127] : text;
    }

    private void FillMicrophones()
    {
        ClearItems(_microphone);
        AddMic("Automatic", "best one", null);
        foreach (MicInfo mic in _state?.Mics ?? [])
        {
            string note = mic.Use switch
            {
                MicUse.Ready => "",
                MicUse.BluetoothOff => "off for music",
                MicUse.DisabledInWindows => "off in Windows",
                MicUse.Unavailable => "not available",
                MicUse.Ignored => "never used",
                _ => mic.Id == _state!.ActiveId ? "live" : "",
            };
            AddMic(Short(mic.Name), note, mic.Id, mic.Use != MicUse.DisabledInWindows);
        }

        void AddMic(string text, string note, string? id, bool enabled = true)
        {
            var item = new ToolStripMenuItem(text) { Tag = new Row(RowKind.Choice) { Note = note }, Checked = _state?.ForcedId == id, Enabled = enabled };
            item.Click += (_, _) => Send(Command.Force, id);
            _microphone.DropDownItems.Add(item);
        }
        if (_microphone.DropDown.Visible) MenuLook.Measure((ToolStripDropDownMenu)_microphone.DropDown);
    }

    /// <summary>"Microphone (KREO KAST)" is just KREO KAST.</summary>
    private static string Short(string mic) => System.Text.RegularExpressions.Regex.Replace(mic, @"^(Microphone|Mic|Headset|Headset Microphone) \((.+)\)$", "$2");

    private static void ClearItems(ToolStripMenuItem menu)
    {
        ToolStripItem[] old = [.. menu.DropDownItems.Cast<ToolStripItem>()];
        menu.DropDownItems.Clear();
        foreach (ToolStripItem item in old) item.Dispose();
    }

    // Windows has no scroll event for tray icons. While the pointer rests on the icon, the wheel
    // is read through raw input; the rest of the time the mouse is not listened to at all.
    private void StartHover()
    {
        _hover = Cursor.Position;
        _input.Listen(keyboard: false, mouse: true);
        _hoverTimer.Start();
    }

    private void StopHover()
    {
        _hoverTimer.Stop();
        _wheel = 0;
        _input.Listen(keyboard: false, mouse: false);
    }

    private bool OverIcon()
    {
        Point p = Cursor.Position;
        return Math.Abs(p.X - _hover.X) <= 3 && Math.Abs(p.Y - _hover.Y) <= 3;
    }

    private void OnWheel(int delta)
    {
        if (_state is null || !_hoverTimer.Enabled || !OverIcon()) return;
        _wheel += delta;
        int notches = _wheel / 120;
        if (notches == 0) return;
        _wheel -= notches * 120;
        _volume = Math.Clamp(_volume + notches * VolumeStep, 0, 150);
        _volumeSentAt = Environment.TickCount64;
        Send(Command.Volume, _volume.ToString());
    }

    private static bool LightTaskbar() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0) is 1;

    private void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs e) => _ui.Post(_ => Show(_state), null);

    protected override void ExitThreadCore()
    {
        SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
        _icon.Visible = false;
        _icon.Dispose();
        _input.Dispose();
        _shutdown.Dispose();
        _engine.Dispose();
        base.ExitThreadCore();
    }
}
