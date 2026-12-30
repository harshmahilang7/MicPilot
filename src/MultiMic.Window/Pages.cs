using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using MultiMic.Core;
using static MultiMic.Window.Parts;

namespace MultiMic.Window;

public partial class MainWindow
{
    public const string Repository = "https://github.com/harshmahilang7/MicPilot";

    /// <summary>"Microphone (KREO KAST)" is just KREO KAST.</summary>
    private static string Short(string mic) => System.Text.RegularExpressions.Regex.Replace(mic, @"^(Microphone|Mic|Headset|Headset Microphone) \((.+)\)$", "$2");

    private ToggleButton Toggle(string name, string command, Func<EngineState, bool> now, Func<EngineState, bool>? possible = null)
    {
        ToggleButton b = Switch(name, on => Send(command, on.ToString()));
        _sync.Add(s => { b.IsChecked = now(s); if (possible is not null) b.IsEnabled = possible(s); });
        return b;
    }

    private Border Pick(string name, string[] options, Action<int> chosen, Func<EngineState, int> now)
    {
        Border b = Choice(name, options, chosen, out Action<int> show);
        _sync.Add(s => show(now(s)));
        return b;
    }

    private Border Noise() => Pick("Noise cancellation", ["Off", "Low", "Medium", "High"],
        i => { if (i == 0) Send(Command.NoiseOn, "False"); else Send(Command.NoiseStrength, ((NoiseLevel)i).ToString()); }, s => s.NoiseOn ? (int)s.NoiseStrength : 0);

    private Grid Echo()
    {
        Grid row = Row("Echo cancellation", " ", Toggle("Echo cancellation", Command.EchoOff, s => s.EchoOff));
        _sync.Add(s => row.About().Text = s.EchoOff && s.HearsSpeakers ? "Your mic hears the speakers; it is being taken out" : "What your speakers play does not go back to the others");
        return row;
    }

    private ToggleButton OnlyMe()
    {
        ToggleButton b = Switch("Only my voice", on => { if (_state?.VoiceRegistered == true) Send(Command.VoiceOnly, on.ToString()); else Open("voice"); });
        _sync.Add(s => b.IsChecked = s.VoiceOnly);
        return b;
    }

    // ---- translation: off, English, fluent Hindi ----

    private void SetTranslation(int mode)
    {
        if (_state is not { } s) return;
        if (mode == 0) { Send(Command.Translate, "off"); return; }
        if (s.AiParts.FirstOrDefault(p => p.Name == (mode == 2 ? AiParts.Hindi : AiParts.English)) is not { Installed: true }) { Open("models"); return; }
        if (!s.VoiceRegistered) { Open("voice"); return; }
        void Go(string how) { Send(Command.FluentHindi, (mode == 2).ToString()); if (s.Translate == TranslateStatus.Off) Send(Command.Translate, how); }
        if (s.TranslateAccepted) { Go("on"); return; }
        Question("Your voice, spoken by AI", "What you say is spoken by an AI copy of your own voice, up to a second later.\n\nThe people you talk to cannot hear that it is AI, so you must tell them yourself. Will you do that?", "I will tell them", () => Go("accept"));
        foreach (var f in _sync) f(s);
    }

    private Border Translate() => Pick("Translation", ["Off", "English", "Fluent Hindi"], SetTranslation, s => s.Translate == TranslateStatus.Off ? 0 : s is { FluentHindi: true, HindiInstalled: true } ? 2 : 1);

    private static string TranslateWord(EngineState s) => s.Translate switch
    {
        TranslateStatus.Loading => "Loading the models, about 20 seconds", TranslateStatus.Ready => s.FluentHindi ? "Halting Hindi goes out fluent" : "Hindi goes out as English, in your voice",
        TranslateStatus.Failed => "Not working; your normal voice is sent", TranslateStatus.Missing => "Not installed yet, see AI models", _ => "Speak Hindi, be heard in English or in fluent Hindi",
    };

    private IEnumerable<UIElement> Home()
    {
        Grid translate = Row("Translation", " ", Translate()), only = Row("Only my voice", " ", OnlyMe()), camera = Row("Camera", " ", CameraSwitch()), meeting = Row("Meeting notes", " ", MeetingButton());
        _sync.Add(s =>
        {
            translate.About().Text = TranslateWord(s);
            only.About().Text = !s.VoiceRegistered ? "Register your voice first, it takes 15 seconds" : s.VoiceFailed ? "Not working at the moment, others can be heard" : "Other people in the room are left out";
            camera.About().Text = s.CameraOff ? "MicPilot Camera shows black" : "MicPilot Camera shows you";
            meeting.About().Text = s.MeetingNotes ? "Writing down what everyone says" : s.NotesBusy ? "Writing the summary" : "Everyone's words, a summary and the tasks";
        });
        yield return Group("Your sound", Row("Noise cancellation", "Fans, keys and street noise", Noise()), Echo(), only, translate);
        yield return Group("Your call", camera, meeting, Row("Hear my voice", "In your headphones, as the others hear you", Toggle("Hear my voice", Command.Sidetone, s => s.Sidetone)));
    }

    private IEnumerable<UIElement> Microphones()
    {
        var list = new StackPanel();
        MicInfo[] shown = [];
        var parts = new Dictionary<string, (Meter Meter, TextBlock About, ToggleButton Use, Button Pick)>();
        Button auto = Button("Choose by itself", () => Send(Command.Force));
        _sync.Add(s =>
        {
            if (!shown.Select(m => m.Id + m.Name).SequenceEqual(s.Mics.Select(m => m.Id + m.Name)))
            {
                shown = s.Mics;
                parts.Clear();
                list.Children.Clear();
                var rows = new List<UIElement>();
                foreach (MicInfo mic in shown)
                {
                    var meter = new Meter { Width = 120, Height = 14, Margin = new Thickness(0, 0, 18, 0), VerticalAlignment = VerticalAlignment.Center };
                    ToggleButton use = Switch("Use " + mic.Name, on => Send(on ? Command.UseMic : Command.IgnoreMic, mic.Id));
                    Button pick = Button("Use only this", () => Send(Command.Force, mic.Id)).With(b => b.Margin = new Thickness(0, 0, 14, 0));
                    Grid row = Row(Short(mic.Name), " ", Line(meter, pick, use));
                    parts[mic.Id] = (meter, row.About(), use, pick);
                    rows.Add(row);
                }
                list.Children.Add(Group("Your microphones", [.. rows]));
            }
            foreach (MicInfo mic in s.Mics)
            {
                var (meter, about, use, pick) = parts[mic.Id];
                meter.Set(s.Meters?.FirstOrDefault(m => m.Id == mic.Id)?.Db);
                use.IsChecked = mic.Use is not (MicUse.Ignored or MicUse.DisabledInWindows or MicUse.BluetoothOff);
                use.IsEnabled = mic.Use is not (MicUse.DisabledInWindows or MicUse.BluetoothOff);
                pick.Visibility = s.ForcedId == mic.Id || mic.Use is MicUse.DisabledInWindows or MicUse.Ignored ? Visibility.Hidden : Visibility.Visible;
                about.Text = mic.Use switch
                {
                    MicUse.BluetoothOff => "Off, so that music keeps its quality", MicUse.DisabledInWindows => "Turned off in Windows", MicUse.Unavailable => "Not available now", MicUse.Ignored => "Never used", MicUse.Ready => "Ready",
                    _ when s.Problem is { } p && p.Name == mic.Name => p.Kind switch { MicTrouble.Deaf => "Hears nothing: check its plug and mute button", MicTrouble.Muted => "Muted in Windows; choose \"Use only this\" to turn it on", _ => "Crackles: check its cable or battery" },
                    _ when s.ForcedId == mic.Id => "The only one used, chosen by you", _ => mic.Id == s.ActiveId ? "Live" : "Listening",
                };
            }
            auto.Visibility = s.ForcedId is null ? Visibility.Collapsed : Visibility.Visible;
        });
        yield return list;
        yield return auto.With(b => { b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(0, 0, 0, 20); });
        ToggleButton music = Switch("Keep music quality", on => Send(Command.Bluetooth, (!on).ToString()));
        Slider volume = Slide("Volume", 150, v => Send(Command.Volume, v.ToString())), ear = Slide("Loudness in your headphones", 100, v => Send(Command.SidetoneVolume, v.ToString()));
        TextBlock percent = Text("", 13, "Soft").With(t => { t.Width = 44; t.TextAlignment = TextAlignment.Right; t.VerticalAlignment = VerticalAlignment.Center; });
        Grid musicRow = Row("Keep music quality", " ", music);
        _sync.Add(s =>
        {
            music.IsChecked = !s.UseBluetoothMics;
            musicRow.About().Text = s is { UseBluetoothMics: false, SpoilsMusic: { } app } ? $"{app} uses your headphones' own mic, which spoils the music. Choose MicPilot in it." : "Bluetooth headphones sound like a phone call while their own mic is used";
            if (!volume.IsMouseCaptureWithin) volume.Value = s.VolumePercent;
            if (!ear.IsMouseCaptureWithin) ear.Value = s.SidetonePercent;
            percent.Text = $"{s.VolumePercent}%";
        });
        yield return Group("Sound", Row("Volume", "What the others get", Line(volume, percent)), Row("Even level", "Every mic equally loud, near or far", Toggle("Even level", Command.EvenLevel, s => s.EvenLevel)), musicRow,
            Row("Hear my voice", "In your headphones", Line(ear.With(e => e.Margin = new Thickness(0, 0, 16, 0)), Toggle("Hear my voice", Command.Sidetone, s => s.Sidetone))));
    }

    private const string ReadAloud = "नमस्ते, यह मेरी आवाज़ है। मैं दोस्तों से बात करने और मीटिंग के लिए यह ऐप इस्तेमाल कर रहा या रही हूँ। आज मौसम अच्छा है और शाम को चाय पीनी है।\n\nHello, this is my voice. I talk with friends, join meetings and play games, and I want people to hear only me.";

    private IEnumerable<UIElement> Voice()
    {
        TextBlock status = Text("", 15, bold: true), read = Text(ReadAloud, 15).With(t => { t.LineHeight = 24; t.Margin = new Thickness(0, 14, 0, 0); });
        var progress = new Border { Height = 4, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 14, 0, 0) }.Paint(Border.BackgroundProperty, "Live");
        Button start = Button("Start", () => Send(Command.VoiceRegister), strong: true), file = Button("Use a recording", ChooseRecording), delete = Button("Delete my voice", () =>
            Question("Delete your voice?", "Only my voice, translation and fluent Hindi stop working until you register again.", "Delete", () => Send(Command.VoiceDelete)));
        Meter heard = new() { Height = 12, Width = 260 }, passed = new() { Height = 12, Width = 260 };
        var box = new StackPanel { Margin = new Thickness(18) };
        foreach (UIElement e in new UIElement[] { status, read, progress, Line(start, file, delete).With(l => l.Margin = new Thickness(0, 18, 0, 0)) }) box.Children.Add(e);
        _sync.Add(s =>
        {
            bool busy = s.VoiceStep is VoiceStep.Recording or VoiceStep.Checking;
            status.Text = s.VoiceStep switch
            {
                VoiceStep.Recording => "Read this aloud in your normal voice. Nobody else should speak now.", VoiceStep.Checking => "Keep speaking, anything you like. Checking that your voice gets through.",
                VoiceStep.Done => "Your voice is registered.", VoiceStep.Failed => s.VoiceProblem ?? "Your voice was not recognised well enough. Try a quieter place, closer to the mic.",
                _ => s.VoiceRegistered ? "Your voice is registered." : "Speak for 15 seconds. The recording stays on this PC, encrypted.",
            };
            read.Visibility = busy || !s.VoiceRegistered ? Visibility.Visible : Visibility.Collapsed;
            progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            progress.Width = Math.Max(4, box.ActualWidth * Math.Clamp(s.VoiceProgress, 0, 100) / 100);
            start.Content = s.VoiceRegistered ? "Register again" : "Start";
            start.Paint(BackgroundProperty, s.VoiceRegistered ? "Chosen" : "Live").Paint(ForegroundProperty, s.VoiceRegistered ? "Text" : "OnLive");
            start.IsEnabled = file.IsEnabled = !busy;
            delete.Visibility = s.VoiceRegistered && !busy ? Visibility.Visible : Visibility.Collapsed;
            heard.Set(s.HeardDb == 0 ? null : s.HeardDb);
            passed.Set(s.PassedDb == 0 ? null : s.PassedDb);
        });
        Send(Command.VoiceWatch, bool.TrueString);
        _onClose = () => { Send(Command.VoiceCancel); Send(Command.VoiceWatch, bool.FalseString); };
        yield return Group("Registration", box);
        yield return Group("Only my voice", Row("Only my voice", "Turn it on, then let someone else speak: the second bar should stay low", OnlyMe()), Row("Your mic hears", "", heard), Row("The others hear", "", passed));
        int[] spaces = [100, 300, 1000, 5000, 0];
        Grid learn = Row("Improve my voice by itself", " ", Toggle("Improve my voice by itself", Command.CollectVoice, s => s.CollectVoice, s => s.VoiceRegistered));
        _sync.Add(s => learn.About().Text = $"While translation is on: saves short samples and uses the best one. {s.SampleCount} saved, {s.SampleMb} MB");
        yield return Group("The AI voice", learn, Row("Space for samples", "", Pick("Space", ["100 MB", "300 MB", "1 GB", "5 GB", "Unlimited"], i => Send(Command.SampleLimit, spaces[i].ToString()), s => Array.IndexOf(spaces, s.SampleLimitMb))),
            Row("Delete useless samples", "Never your names, corrections or notes", Toggle("Delete useless samples", Command.CleanSamples, s => s.CleanSamples)), Row("Samples", "Ordinary sound files you can hear and delete", Button("Open folder", () => { if (_state is { SampleCount: > 0 } s) Start(s.SampleFolder); })));
    }

    private void ChooseRecording()
    {
        var d = new OpenFileDialog { Title = "Choose a recording of your voice, 15 seconds or more", Filter = "Recordings|*.wav;*.mp3;*.m4a;*.aac;*.wma;*.flac;*.mp4;*.ogg;*.opus|All files|*.*" };
        if (d.ShowDialog(this) == true)
            Question("Is this your own voice?", "MicPilot learns to recognise the voice in this recording and may later speak with it. Use only your own.", "Yes, it is mine", () => Send(Command.VoiceFile, d.FileName));
    }

    private IEnumerable<UIElement> Translation()
    {
        Grid row = Row("Translation", " ", Translate());
        _sync.Add(s => row.About().Text = TranslateWord(s));
        yield return Group("Translation", row, Row("Confident English", "Removes hesitation, also when you speak English", Toggle("Confident English", Command.Confident, s => s.TranslateConfident, s => !s.FluentHindi)));

        // Practice: the sentence on screen is what was meant, so a difference is a mistake to learn from.
        int at = -1, right = 0, wrong = 0, seen = -1;
        TextBlock hint = Text("", 13, "Soft"), sentence = Text("", 24).With(t => t.Margin = new Thickness(0, 10, 0, 4));
        Button go = Button("Start practice", () => { }), skip = Button("Skip", () => { });
        void Next() { if (++at >= Learned.Practice.Length) at = -1; sentence.Text = at < 0 ? "" : Learned.Practice[at]; }
        go.Click += (_, _) => { if (at >= 0) { at = -1; sentence.Text = ""; } else { (right, wrong) = (0, 0); Next(); hint.Text = "Read this aloud, as fast as you normally speak."; } if (_state is { } s) foreach (var f in _sync) f(s); };
        skip.Click += (_, _) => Next();
        var practice = new StackPanel { Margin = new Thickness(18) };
        foreach (UIElement e in new UIElement[] { hint, sentence, Line(go, skip).With(l => l.Margin = new Thickness(0, 12, 0, 0)) }) practice.Children.Add(e);

        var list = new StackPanel();
        SaidInfo[] shown = [];
        _sync.Add(s =>
        {
            bool ready = s.Translate == TranslateStatus.Ready;
            go.IsEnabled = ready || at >= 0;
            go.Content = at < 0 ? "Start practice" : $"Stop ({at + 1} of {Learned.Practice.Length})";
            skip.Visibility = at < 0 ? Visibility.Collapsed : Visibility.Visible;
            sentence.Visibility = at < 0 ? Visibility.Collapsed : Visibility.Visible;
            if (at < 0) hint.Text = !ready ? "Turn translation on to practise." : right + wrong > 0 ? $"{right} understood, {wrong} learned. Practise again to see the difference." : "Read 20 everyday sentences. What is misheard is remembered. Not during a call: the result is sent as usual.";
            if (s.Said is not { } said) return;
            if (seen >= 0 && at >= 0)
                foreach (SaidInfo x in said.Where(x => x.Id > seen).Reverse())
                {
                    if (at < 0) break;
                    double alike = Learned.Alike(Learned.Plain(x.Heard), Learned.Plain(Learned.Practice[at]));
                    if (alike < 0.3) { hint.Text = $"Heard \"{x.Heard}\". Please read the sentence again, or skip it."; continue; }
                    if (alike > 0.93) { right++; hint.Text = "Understood."; }
                    else { wrong++; Send(Command.Correct, $"{x.Id}\n{Learned.Practice[at]}"); hint.Text = $"Heard \"{x.Heard}\". Learned for next time."; }
                    Next();
                }
            seen = said.Length > 0 ? said[0].Id : Math.Max(seen, 0);
            if (said.SequenceEqual(shown) || list.IsKeyboardFocusWithin) return;
            shown = said;
            list.Children.Clear();
            list.Children.Add(Group($"Said lately{(s.LearnedCount > 0 ? $", {s.LearnedCount} mistakes learned" : "")}", said.Length == 0
                ? [Row("Nothing yet", "What you say while translation is on appears here. It is not saved.", null)] : [.. said.Take(12).Select(Said)]));
        });
        yield return Group("Teach it how you speak", practice);
        yield return list;
        Button forget = Button("Forget what was learned", () => Question("Forget everything learned?", "All corrections are deleted.", "Forget", () => Send(Command.ForgetLearned)));
        _sync.Add(s => forget.Visibility = s.LearnedCount > 0 ? Visibility.Visible : Visibility.Collapsed);
        yield return forget.With(b => b.HorizontalAlignment = HorizontalAlignment.Left);
    }

    private UIElement Said(SaidInfo x)
    {
        var box = new StackPanel();
        Button fix = Button("Correct", () => { });
        box.Children.Add(Row(x.Heard, x.English, fix));
        fix.Click += (_, _) =>
        {
            if (box.Children.Count > 1) { box.Children.RemoveAt(1); return; }
            var meant = new TextBox { Text = x.Heard, Width = 420, Margin = new Thickness(0, 0, 10, 0) };
            void Save() { if (meant.Text.Trim() != "") Send(Command.Correct, $"{x.Id}\n{meant.Text.Trim()}"); box.Children.RemoveAt(1); fix.Content = "Learned"; }
            meant.KeyDown += (_, e) => { if (e.Key == Key.Enter) Save(); };
            box.Children.Add(Line(meant, Button("Save what I really said", Save, strong: true)).With(l => l.Margin = new Thickness(18, 0, 18, 14)));
            meant.Focus();
            meant.SelectAll();
        };
        return box;
    }

    private Button MeetingButton()
    {
        Button b = Button("", () => Send(Command.MeetingNotes, (_state?.MeetingNotes != true).ToString())).With(x => x.Margin = default);
        _sync.Add(s => { b.Content = s.MeetingNotes ? "End meeting" : "Start"; b.IsEnabled = s.NotesInstalled || s.MeetingNotes; });
        return b;
    }

    private IEnumerable<UIElement> Notes()
    {
        Grid meeting = Row("Meeting notes", " ", MeetingButton());
        _sync.Add(s => meeting.About().Text = s.MeetingNotes ? "Writing down what everyone says. End the meeting to get the summary." : s.NotesBusy ? "Writing the summary, this takes a moment" : "Everyone's words, a summary and the tasks. Tell the others that you take notes.");
        yield return Group("Notes", meeting, Row("Daily notes", "Writes down what you say, with the time, in Hindi and English", Toggle("Daily notes", Command.TakeNotes, s => s.TakeNotes)));
        Grid missing = Row("Notes need an AI model", "Download it once, then they work without internet", Button("See AI models", () => Open("models"), strong: true));
        missing.Margin = new Thickness(4, 0, 4, 22);
        _sync.Add(s => missing.Visibility = s.NotesInstalled ? Visibility.Collapsed : Visibility.Visible);
        yield return missing;
        var list = new StackPanel();
        string shown = "";
        _sync.Add(s =>
        {
            FileInfo[] files = Directory.Exists(s.NotesFolder) ? [.. new DirectoryInfo(s.NotesFolder).EnumerateFiles("*.md").OrderByDescending(f => f.LastWriteTime).Take(30)] : [];
            bool writing = s.MeetingNotes || s.NotesBusy;
            string now = writing + string.Join("|", files.Select(f => f.Name + f.Length));
            if (now == shown && list.Children.Count > 0) return;
            shown = now;
            list.Children.Clear();
            list.Children.Add(Group("Written lately", files.Length == 0 ? [Row("No notes yet", "They are text files on this PC only.", null)]
                : [.. files.Select(f => Note(f, writing))]));
        });
        yield return list;
        yield return Button("Open the folder", () => { if (_state is { } s && Directory.Exists(s.NotesFolder)) Start(s.NotesFolder); }).With(b => b.HorizontalAlignment = HorizontalAlignment.Left);
    }

    private IEnumerable<UIElement> Models()
    {
        (string Name, string Title, string About)[] parts =
        [
            (AiParts.Notes, "Notes", "Meeting and daily notes, in Hindi and English"),
            (AiParts.English, "Hindi to English", "Speak Hindi, be heard in English in your own voice"),
            (AiParts.Hindi, "Fluent Hindi", "Halting Hindi comes out fluent, in your own voice"),
        ];
        var rows = new List<UIElement>();
        foreach (var (name, title, about) in parts)
        {
            Button button = null!;
            button = Button("", () => Send(_state?.AiParts.FirstOrDefault(p => p.Name == name)?.Percent is null ? Command.GetPart : Command.StopPart, name)).With(b => b.Margin = default);
            TextBlock ready = Text("Installed", 14, "Live", bold: true);
            var bar = new ProgressBar { Height = 4, Maximum = 100, BorderThickness = default, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed }.Paint(BackgroundProperty, "Chosen").Paint(ForegroundProperty, "Live");
            var right = new Grid();
            right.Children.Add(button);
            right.Children.Add(ready);
            Grid row = Row(title, " ", right);
            ((StackPanel)row.Children[0]).Children.Add(bar);
            rows.Add(row);
            _sync.Add(s =>
            {
                AiPart? p = s.AiParts.FirstOrDefault(x => x.Name == name);
                bool installed = p is { Installed: true };
                ready.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
                button.Visibility = installed || p is null ? Visibility.Collapsed : Visibility.Visible;
                button.Content = p?.Percent is null ? $"Download {p?.Bytes / 1e9:F1} GB" : "Stop";
                button.Paint(BackgroundProperty, p?.Percent is null ? "Live" : "Chosen").Paint(ForegroundProperty, p?.Percent is null ? "OnLive" : "Text");
                bar.Visibility = p?.Percent is null ? Visibility.Collapsed : Visibility.Visible;
                bar.Value = p?.Percent ?? 0;
                row.About().Text = p is null ? "Needs an NVIDIA graphics card" : p.Percent is { } done ? $"Downloading, {done} %. You can close this window." : p.Problem ?? about;
            });
        }
        yield return Group("AI models", [.. rows]);
        yield return Text("They are optional; without them everything else works. What two parts share is downloaded once. They run on this PC only, and take memory only while in use. Translation needs an NVIDIA card with 12 GB to be quick.", 13, "Soft").With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(4, 0, 0, 0); });
    }

    /// <summary>The notes of a day keep their name, since the day's next words are added to that file; so does everything while a meeting is being written.</summary>
    private UIElement Note(FileInfo file, bool writing)
    {
        string name = Path.GetFileNameWithoutExtension(file.Name), about = file.LastWriteTime.ToString("d MMMM, HH:mm");
        Button open = Button("Open", () => Start(file.FullName));
        if (writing) return Row(name, about, open);
        Grid row = null!;
        Button delete = Button("Delete", () => Question("Delete this note?", $"\"{name}\" goes to the Recycle Bin. Until that is emptied you can bring it back from there.", "Delete", () =>
        {
            if (!RecycleBin.Move(file.FullName)) row.About().Text = "Not deleted: the file is open in another app."; // else the list notices by itself
        })).With(b => b.Margin = default);
        if (DateTime.TryParseExact(name, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out _)) return row = Row(name, about, Line(open, delete));
        var box = new StackPanel();
        Button rename = Button("Rename", () => { });
        row = Row(name, about, Line(rename, open, delete));
        box.Children.Add(row);
        rename.Click += (_, _) =>
        {
            if (box.Children.Count > 1) { box.Children.RemoveAt(1); return; }
            var text = new TextBox { Text = name, Width = 420, MaxLength = 120, Margin = new Thickness(0, 0, 10, 0) };
            string[] people;
            try { people = NotePeople.In(File.ReadAllText(file.FullName)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { people = []; }
            (string Was, TextBox Is)[] fields = [.. people.Select(p => (p, new TextBox { Text = p, Width = 260, MaxLength = 40 }))];
            void Save()
            {
                string wanted = string.Join(" ", text.Text.Split(Path.GetInvalidFileNameChars())).Trim().TrimEnd('.');
                (string, string)[] names = [.. fields.Select(f => (f.Was, f.Is.Text.Trim())).Where(f => f.Item2 != "" && f.Item2 != f.Was)];
                bool same = wanted == "" || wanted == name;
                try
                {
                    if (names.Length > 0) File.WriteAllText(file.FullName, NotePeople.Rename(File.ReadAllText(file.FullName), names), new System.Text.UTF8Encoding(true));
                    if (same) { box.Children.RemoveAt(1); return; }
                    File.Move(file.FullName, Path.Combine(file.DirectoryName!, wanted + ".md"));
                    box.Children.RemoveAt(1);
                } // the list shows the new name by itself
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { row.About().Text = "Not renamed: the name is taken, or the file is open in another app."; }
            }
            var form = new StackPanel { Margin = new Thickness(18, 0, 18, 14) };
            form.Children.Add(Line(text, Button("Save", Save, strong: true)));
            if (fields.Length > 0) form.Children.Add(Text("Who spoke? Put in the names, they change everywhere in these notes.", 13, "Soft").With(t => t.Margin = new Thickness(0, 12, 0, 6)));
            foreach (var (was, field) in fields)
                form.Children.Add(Line(Text(was, 14, "Text").With(t => { t.Width = 150; t.VerticalAlignment = VerticalAlignment.Center; }), field).With(l => l.Margin = new Thickness(0, 4, 0, 0)));
            foreach (TextBox any in fields.Select(f => f.Is).Append(text)) any.KeyDown += (_, e) => { if (e.Key == Key.Enter) Save(); };
            box.Children.Add(form);
            text.Focus();
            text.SelectAll();
        };
        return box;
    }

    private ToggleButton CameraSwitch()
    {
        ToggleButton b = Switch("Camera", on => Send(Command.Camera, (!on).ToString()));
        _sync.Add(s => { b.IsChecked = !s.CameraOff; b.IsEnabled = s.CameraAllowed; });
        return b;
    }

    /// <summary>Quality and speed, from what this camera really has. Rebuilt when the choice changes, because not every size has every speed.</summary>
    private StackPanel CameraPicture()
    {
        var host = new StackPanel();
        string built = "";
        _sync.Add(s =>
        {
            CameraMode[] modes = CameraMode.Known(), sizes = CameraMode.Sizes(modes);
            string now = $"{s.CameraSize} {s.CameraRate} {string.Join("|", modes.AsEnumerable())}";
            if (now == built) return;
            built = now;
            host.Children.Clear();
            if (sizes.Length == 0) return; // no camera was ever seen
            CameraMode? size = sizes.FirstOrDefault(m => $"{m.Width}x{m.Height}" == s.CameraSize);
            int[] rates = CameraMode.Rates(modes, size?.Width ?? 0, size?.Height ?? 0);
            void Set(CameraMode? to, int rate) => Send(Command.CameraPicture, $"{to?.Width ?? 0} {to?.Height ?? 0} {rate}");
            Border quality = Choice("Quality", ["Auto", .. sizes.Select(m => m.Name)], i =>
            {
                CameraMode? to = i == 0 ? null : sizes[i - 1];
                Set(to, CameraMode.Rates(modes, to?.Width ?? 0, to?.Height ?? 0).Contains(s.CameraRate) ? s.CameraRate : 0);
            }, out Action<int> showSize);
            Border speed = Choice("FPS", ["Auto", .. rates.Select(r => $"{r}")], i => Set(size, i == 0 ? 0 : rates[i - 1]), out Action<int> showRate);
            showSize(size is null ? 0 : Array.IndexOf(sizes, size) + 1);
            showRate(Array.IndexOf(rates, s.CameraRate) + 1);
            string best = string.Join(", ", sizes.Select(m => $"{m.Name} up to {CameraMode.Rates(modes, m.Width, m.Height).DefaultIfEmpty(m.Rate).Max()} FPS"));
            host.Children.Add(Group("Picture", Row("Quality", $"Your camera: {best}", quality),
                Row("FPS", "Auto: your meeting app takes the best it can. A change counts when the app next turns the camera on.", speed)));
        });
        return host;
    }

    private IEnumerable<UIElement> CameraPage()
    {
        Grid row = Row("Camera", " ", CameraSwitch());
        _sync.Add(s => row.About().Text = !s.CameraAllowed ? "MicPilot Camera is not installed" : (s.CameraOff ? "The others see black" : "The others see you") + $". {s.CameraHotkey} changes it from anywhere.");
        yield return Group("MicPilot Camera", row, Row("Choose it once in your meeting app", "Pick \"MicPilot Camera\" in Zoom, Meet, Teams or Discord. Then turning the camera off and on never throws you out of the meeting.", null),
            Row("Chrome and Edge", "Set MicPilot Camera as the usual camera for all websites", Button("Copy the address", () => Clipboard.SetText("chrome://settings/content/camera"))));
        yield return CameraPicture();
        yield return Text("An app that uses the real camera directly still shows you when the camera is off here.", 13, "Soft").With(t => t.Margin = new Thickness(4, 0, 0, 0));
    }

    private IEnumerable<UIElement> Apps()
    {
        var list = new StackPanel();
        AppInfo[] apps = [];
        string shown = "?";
        _sync.Add(s =>
        {
            if (s.Apps is { } now) apps = [.. now.Where(a => !a.App.StartsWith("MultiMic", StringComparison.OrdinalIgnoreCase))];
            string key = string.Join("|", apps.Select(a => a.App)) + "#" + string.Join("|", s.ProfileApps) + "#" + s.ProfileActive;
            if (key == shown) return;
            shown = key;
            list.Children.Clear();
            string[] all = [.. apps.Select(a => a.App).Union(s.ProfileApps, StringComparer.OrdinalIgnoreCase).Order()];
            list.Children.Add(Group("Settings of its own for an app", all.Length == 0 ? [Row("No app is using a microphone", "Start a call, then the app appears here.", null)] : [.. all.Select(a =>
            {
                bool own = s.ProfileApps.Contains(a, StringComparer.OrdinalIgnoreCase);
                return Row(a, a.Equals(s.ProfileActive, StringComparison.OrdinalIgnoreCase) ? "Its own settings are in use now" : own ? "Has its own settings" : "Uses the normal settings",
                    own ? Button("Forget", () => Send(Command.ProfileDelete, a)) : Button("Remember settings", () => Send(Command.ProfileSave, a)));
            })]));
        });
        yield return list;
        yield return Text("Talk mode, noise cancellation, only my voice, even level and translation can differ for an app. They are used while it records from MicPilot, and what you change meanwhile is kept for that app only.", 13, "Soft").With(t => { t.Margin = new Thickness(4, 0, 0, 22); t.LineHeight = 20; });
        yield return Group("Mute", Row("Mute silences every app", "Also apps that use a real mic directly; that mic is then muted in Windows", Toggle("Mute silences every app", Command.MuteAllApps, s => s.MuteAllApps)));
    }

    private IEnumerable<UIElement> Shortcuts()
    {
        TextBlock hint = Text("Shortcuts work in every app. The keys also reach that app, so pick ones it does not use.", 13, "Soft").With(t => t.Margin = new Thickness(4, 0, 0, 0));
        string? capturing = null;
        (string Command, Func<EngineState, string> Now, Button Key)[] keys = [.. new (string, Func<EngineState, string>)[] { (Command.ToggleHotkey, s => s.ToggleHotkey), (Command.ModeHotkey, s => s.ModeHotkey), (Command.CameraHotkey, s => s.CameraHotkey) }
            .Select(k => (k.Item1, k.Item2, Button("", () => { }).With(b => { b.MinWidth = 150; b.Margin = default; })))];
        void Names() { if (_state is { } s) foreach (var k in keys) k.Key.Content = capturing == k.Command ? "Press a key" : k.Now(s); }
        foreach (var k in keys) k.Key.Click += (_, _) => { capturing = k.Command; hint.Text = "Press the keys you want, or a middle or side mouse button. Esc cancels."; Names(); };
        _sync.Add(_ => Names());

        void Take(Hotkey h)
        {
            string text = h.ToString();
            if (text.Length == 0) hint.Text = "That key cannot be used. Try another one.";
            else if (h.IsTypingKey) hint.Text = $"\"{text}\" alone would be pressed while typing. Add Ctrl, Alt or Shift, or use an F key.";
            else if (_state is { } s && keys.Any(k => k.Command != capturing && k.Now(s) == text)) hint.Text = $"{text} is already used for something else.";
            else { Send(capturing!, text); capturing = null; hint.Text = $"Saved: {text}"; }
            Names();
        }
        KeyModifiers Held() => ((Keyboard.Modifiers & ModifierKeys.Control) != 0 ? KeyModifiers.Ctrl : 0) | ((Keyboard.Modifiers & ModifierKeys.Alt) != 0 ? KeyModifiers.Alt : 0) | ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? KeyModifiers.Shift : 0);
        KeyEventHandler down = (_, e) =>
        {
            if (capturing is null) return;
            e.Handled = true;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Escape) { capturing = null; hint.Text = "Nothing changed."; Names(); }
            else if (key is not (Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)) Take(new Hotkey(Held(), KeyInterop.VirtualKeyFromKey(key)));
        };
        MouseButtonEventHandler mouse = (_, e) =>
        {
            int key = e.ChangedButton switch { MouseButton.Middle => 4, MouseButton.XButton1 => 5, MouseButton.XButton2 => 6, _ => 0 };
            if (capturing is not null && key != 0) { e.Handled = true; Take(new Hotkey(Held(), key)); }
        };
        PreviewKeyDown += down;
        PreviewMouseDown += mouse;
        _onClose = () => { PreviewKeyDown -= down; PreviewMouseDown -= mouse; };
        yield return Group("Shortcuts", Row("Microphone", "In Toggle: press to mute or unmute. In Push-to-talk: hold to speak.", keys[0].Key), Row("Change the talk mode", "Between Toggle and Push-to-talk", keys[1].Key), Row("Camera", "Off or on", keys[2].Key));
        yield return hint;
    }

    private IEnumerable<UIElement> About()
    {
        const string run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        string tray = Path.Combine(AppContext.BaseDirectory, "MultiMic.exe");
        ToggleButton start = Switch("Start with Windows", on =>
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(run);
            if (on) key.SetValue("MultiMic", $"\"{tray}\""); else key.DeleteValue("MultiMic", throwOnMissingValue: false);
        });
        using (RegistryKey? key = Registry.CurrentUser.OpenSubKey(run)) start.IsChecked = key?.GetValue("MultiMic") is not null;
        yield return Group("MicPilot", Row("Look", "", Pick("Look", ["Like Windows", "Light", "Dark"], i => Send(Command.Look, ((LookChoice)i).ToString()), s => (int)s.Look)), Row("Start with Windows", "", start), Row("Sound when muting", "A quiet tick", Toggle("Sound when muting", Command.MuteSound, s => s.MuteSound)),
            Row("Tell me when the microphone changes", "A short message with the name of the new one", Toggle("Tell me when the microphone changes", Command.MicMessages, s => s.MicMessages)));
        yield return Group("The project", Row($"Version {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}", "Free and open source, MIT licence", null), Row("Source code and help", Repository["https://".Length..], Button("Open GitHub", () => Start(Repository))),
            Row("Log", "Times and device names, never what was said", Button("Open", () => { string p = Path.Combine(Path.GetDirectoryName(Settings.DefaultPath)!, "log.txt"); if (File.Exists(p)) Start(p); })));
        yield return Text("Everything runs on this PC. No account, no cloud; your voice and your notes never leave it.", 13, "Soft").With(t => t.Margin = new Thickness(4, 0, 0, 0));
    }
}
