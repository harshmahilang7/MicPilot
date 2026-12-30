using System.Text.Json;
using System.Text.Json.Serialization;

namespace MultiMic.Core;

public sealed record Settings
{
    public TalkMode Mode { get; init; } = TalkMode.Toggle;
    public int VolumePercent { get; init; } = 100;
    /// <summary>The one key for the mic: mutes and unmutes in Toggle, is held to speak in push-to-talk.</summary>
    public string ToggleHotkey { get; init; } = "Ctrl+Alt+M";
    /// <summary>Changes between the two.</summary>
    public string ModeHotkey { get; init; } = "Ctrl+Alt+T";
    public string CameraHotkey { get; init; } = "Ctrl+Alt+K";
    /// <summary>MultiMic Camera shows black. Kept, so that a restart never turns the picture on again.</summary>
    public bool CameraOff { get; init; }
    public bool UseBluetoothMics { get; init; } = true;
    public bool NoiseOn { get; init; } = true;
    public NoiseLevel NoiseStrength { get; init; } = NoiseLevel.Medium;

    public bool VoiceOnly { get; init; }
    /// <summary>Hindi to English in the registered voice.</summary>
    public bool Translate { get; init; }
    /// <summary>Hesitant speech is spoken fluently.</summary>
    public bool TranslateConfident { get; init; }
    /// <summary>Hindi comes out as fluent Hindi instead of English.</summary>
    public bool FluentHindi { get; init; }
    /// <summary>The user agreed to tell listeners that the English voice is made by AI.</summary>
    public bool TranslateAccepted { get; init; }
    /// <summary>Names of people and things the user often says, so that they are understood.</summary>
    public string Names { get; init; } = "";
    /// <summary>Where its programs and models are; empty for the usual place.</summary>
    public string TranslateFolder { get; init; } = "";
    /// <summary>Keep saving short clips of the registered voice.</summary>
    public bool CollectVoice { get; init; }
    /// <summary>Most space for those clips; 0 for no limit.</summary>
    public int SampleLimitMb { get; init; } = 300;
    /// <summary>Clips that turned out useless are deleted. Never names, corrections, notes or the registered voice.</summary>
    public bool CleanSamples { get; init; }
    /// <summary>Write down what the user says.</summary>
    public bool TakeNotes { get; init; }
    /// <summary>Same loudness on every mic, near or far.</summary>
    public bool EvenLevel { get; init; } = true;
    /// <summary>Mute also silences apps that record straight from a real mic.</summary>
    public bool MuteAllApps { get; init; } = true;
    /// <summary>"Hear my voice" in the headphones.</summary>
    public bool Sidetone { get; init; }
    public int SidetonePercent { get; init; } = 50;
    /// <summary>A quiet tick when the mic is muted or unmuted.</summary>
    public bool MuteSound { get; init; } = true;
    public bool MicMessages { get; init; } = true;
    /// <summary>Takes the sound of the PC's speakers out of the microphones.</summary>
    public bool EchoOff { get; init; } = true;
    /// <summary>"3840x2160"; empty lets the meeting app choose.</summary>
    public string CameraSize { get; init; } = "";
    /// <summary>Pictures a second; 0 lets the meeting app choose.</summary>
    public int CameraRate { get; init; }
    /// <summary>AI parts still being fetched; goes on after a restart.</summary>
    public string[] WantedParts { get; init; } = [];
    public LookChoice Look { get; init; }
    /// <summary>Mics the user never wants used, by <see cref="MicPolicy.StableName"/>.</summary>
    public string[] IgnoredMics { get; init; } = [];
    /// <summary>Settings of their own for some apps, used while that app records from MultiMic.</summary>
    public AppProfile[] Profiles { get; init; } = [];

    public AppProfile? ProfileOf(string? app) => Profiles.FirstOrDefault(p => p.App.Equals(app, StringComparison.OrdinalIgnoreCase));

    public Settings With(AppProfile p) => this with
    {
        Mode = p.Mode, NoiseOn = p.NoiseOn, NoiseStrength = p.NoiseStrength, VoiceOnly = p.VoiceOnly,
        Translate = p.Translate, TranslateConfident = p.TranslateConfident, EvenLevel = p.EvenLevel,
    };

    public AppProfile ToProfile(string app) => new(app, Mode, NoiseOn, NoiseStrength, VoiceOnly, Translate, TranslateConfident, EvenLevel);

    public Settings Remember(AppProfile profile) => this with { Profiles = [.. Forget(profile.App).Profiles.Append(profile).OrderBy(p => p.App)] };

    public Settings Forget(string app) => this with { Profiles = [.. Profiles.Where(p => !p.App.Equals(app, StringComparison.OrdinalIgnoreCase))] };

    /// <summary>
    /// What to store after a change made while the profile of <paramref name="app"/> was in use:
    /// the profile learns its part, and the usual settings keep theirs.
    /// </summary>
    public Settings Unmix(Settings usual, string app) => With(usual.ToProfile("")).Remember(ToProfile(app));

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MultiMic", "settings.json");

    /// <summary>Never throws: a damaged file gives default settings.</summary>
    public static Settings Load(string path)
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Wire.Indented) ?? new(); }
        catch { return new(); }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temp = path + ".tmp"; // a crash while writing must not damage the real file
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Wire.Indented));
        File.Move(temp, path, overwrite: true);
    }
}

public sealed record AppProfile(string App, TalkMode Mode, bool NoiseOn, NoiseLevel NoiseStrength, bool VoiceOnly, bool Translate, bool TranslateConfident, bool EvenLevel);

public enum TranslateStatus { Off, Missing, Loading, Ready, Failed }

public enum MicUse
{
    Used,
    /// <summary>Closed while no app records, and opened as soon as one does.</summary>
    Ready,
    /// <summary>Bluetooth, and Bluetooth mics are turned off: opening one makes music sound like a phone call.</summary>
    BluetoothOff,
    /// <summary>Turned off in the Windows sound settings; only the user can change that there.</summary>
    DisabledInWindows,
    /// <summary>Should be used but could not be opened.</summary>
    Unavailable,
    /// <summary>The user does not want it used.</summary>
    Ignored,
}

public sealed record MicInfo(string Id, string Name, MicUse Use = MicUse.Used);
public sealed record MicMeter(string Id, int Db);
public enum MicTrouble
{
    /// <summary>Windows has muted the MicPilot microphone itself, so no app hears anything.</summary>
    OwnMuted,
    Crackles,
    /// <summary>It hears nothing although the user speaks.</summary>
    Deaf,
    /// <summary>Muted in Windows or by its own button.</summary>
    Muted,
}

public sealed record MicProblem(string Name, MicTrouble Kind);
public sealed record SaidInfo(int Id, string Heard, string English);
public sealed record AppInfo(string App, bool Muted);

/// <summary>What the engine tells the UI, one JSON object per line.</summary>
public sealed record EngineState
{
    public MicInfo[] Mics { get; init; } = [];
    public string? ActiveId { get; init; }
    public string? ForcedId { get; init; }
    /// <summary>No app records, so every mic is closed.</summary>
    public bool Idle { get; init; }
    /// <summary>An app that uses the mic of Bluetooth headphones itself, which makes music sound like a phone call.</summary>
    public string? SpoilsMusic { get; init; }
    public TalkMode Mode { get; init; }
    public bool Muted { get; init; }
    public bool Open { get; init; }
    public int VolumePercent { get; init; }
    public string ToggleHotkey { get; init; } = "";
    public string ModeHotkey { get; init; } = "";
    public string CameraHotkey { get; init; } = "";
    /// <summary>No app may use a camera.</summary>
    public bool CameraOff { get; init; }
    /// <summary>The user has allowed MultiMic to turn cameras off.</summary>
    public bool CameraAllowed { get; init; }
    /// <summary>Camera off also turns off the real cameras, for apps that use them directly.</summary>
    public bool CameraEverywhere { get; init; }
    public bool CameraFailed { get; init; }
    /// <summary>An app has the real camera open and keeps it although the camera is off.</summary>
    public bool CameraBusy { get; init; }
    /// <summary>Grows when the shortcut is pressed before that.</summary>
    public int CameraAsk { get; init; }
    public bool NoiseOn { get; init; }
    public NoiseLevel NoiseStrength { get; init; }
    public bool MuteAllApps { get; init; }
    public bool Sidetone { get; init; }
    public bool EvenLevel { get; init; }
    public bool UseBluetoothMics { get; init; }
    public int SidetonePercent { get; init; }
    /// <summary>The headphones it plays in; null when off or when none are connected.</summary>
    public string? SidetoneDevice { get; init; }
    /// <summary>"Only my voice" is on.</summary>
    public bool VoiceOnly { get; init; }
    public bool VoiceRegistered { get; init; }
    public TranslateStatus Translate { get; init; }
    public bool TranslateConfident { get; init; }
    public bool FluentHindi { get; init; }
    public bool HindiInstalled { get; init; }
    public bool NotesInstalled { get; init; }
    public AiPart[] AiParts { get; init; } = [];
    public string Names { get; init; } = "";
    public bool TakeNotes { get; init; }
    public bool MeetingNotes { get; init; }
    public bool NotesBusy { get; init; }
    public string NotesFolder { get; init; } = "";
    /// <summary>The meeting notes completed last.</summary>
    public string? NotesFinished { get; init; }
    public bool TranslateAccepted { get; init; }
    public bool CollectVoice { get; init; }
    public int SampleCount { get; init; }
    public int SampleMb { get; init; }
    public int SampleLimitMb { get; init; }
    public bool CleanSamples { get; init; }
    public string SampleFolder { get; init; } = "";
    /// <summary>It is on but not working, so other voices can pass.</summary>
    public bool VoiceFailed { get; init; }
    public VoiceStep VoiceStep { get; init; }
    public int VoiceProgress { get; init; }
    /// <summary>What was wrong with the chosen recording, in words for the user.</summary>
    public string? VoiceProblem { get; init; }
    /// <summary>Levels before and after, in dB. Only kept up to date after <see cref="Command.VoiceWatch"/>.</summary>
    public int HeardDb { get; init; }
    public int PassedDb { get; init; }
    public bool SpeakingWhileMuted { get; init; }
    /// <summary>The "MultiMic" microphone is present in Windows.</summary>
    public bool VirtualMic { get; init; }
    public bool MuteSound { get; init; }
    public bool MicMessages { get; init; }
    public bool EchoOff { get; init; }
    /// <summary>The mic in use hears the speakers right now.</summary>
    public bool HearsSpeakers { get; init; }
    public string CameraSize { get; init; } = "";
    public int CameraRate { get; init; }
    public LookChoice Look { get; init; }
    /// <summary>An app that could not be blocked alone, because Windows would mute the mic for all.</summary>
    public string? CannotBlock { get; init; }
    public MicProblem? Problem { get; init; }
    /// <summary>Only while <see cref="Command.WatchMics"/> is on.</summary>
    public MicMeter[]? Meters { get; init; }
    /// <summary>Apps with settings of their own.</summary>
    public string[] ProfileApps { get; init; } = [];
    /// <summary>The app whose own settings are in use now.</summary>
    public string? ProfileActive { get; init; }
    /// <summary>Only set in the reply to <see cref="Command.Said"/>; the newest first.</summary>
    public SaidInfo[]? Said { get; init; }
    /// <summary>How many mistakes in understanding were corrected.</summary>
    public int LearnedCount { get; init; }
    /// <summary>Only set in the reply to <see cref="Command.Apps"/>.</summary>
    public AppInfo[]? Apps { get; init; }
}

/// <summary>What the UI asks of the engine, one JSON object per line.</summary>
public sealed record Command(string Name, string? Value = null)
{
    public const string ToggleMute = "toggleMute", Mode = "mode", Volume = "volume", ToggleHotkey = "toggleHotkey", ModeHotkey = "modeHotkey", NoiseOn = "noiseOn", NoiseStrength = "noiseStrength", Force = "force",
        VoiceOnly = "voiceOnly", VoiceRegister = "voiceRegister", VoiceFile = "voiceFile", Translate = "translate", Confident = "confident", TakeNotes = "takeNotes", MeetingNotes = "meetingNotes", CollectVoice = "collectVoice", VoiceCancel = "voiceCancel", VoiceDelete = "voiceDelete", VoiceWatch = "voiceWatch",
        Apps = "apps", MuteApp = "muteApp", UnmuteApp = "unmuteApp", KeepMic = "keepMic", MuteAllApps = "muteAllApps",
        Bluetooth = "bluetooth", EvenLevel = "evenLevel", Sidetone = "sidetone", SidetoneVolume = "sidetoneVolume", Quit = "quit",
        Look = "look", EchoOff = "echoOff", CameraPicture = "cameraPicture", GetPart = "getPart", StopPart = "stopPart", MicMessages = "micMessages", FluentHindi = "fluentHindi", CleanSamples = "cleanSamples", SampleLimit = "sampleLimit", Said = "said", Correct = "correct", ForgetLearned = "forgetLearned", Names = "names", CameraHotkey = "cameraHotkey", Camera = "camera", CameraRecheck = "cameraRecheck", MuteSound = "muteSound", IgnoreMic = "ignoreMic", UseMic = "useMic", WatchMics = "watchMics", ProfileSave = "profileSave", ProfileDelete = "profileDelete";
}

public static class Wire
{
    public const string PipeName = "MultiMic.Engine";
    public static readonly JsonSerializerOptions Line = new() { Converters = { new JsonStringEnumConverter() } };
    public static readonly JsonSerializerOptions Indented = new(Line) { WriteIndented = true };
}
