using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using MultiMic.Core;
using static MultiMic.Window.Parts;

namespace MultiMic.Window;

public partial class MainWindow : System.Windows.Window
{
    private readonly EngineClient _engine = new(null, false) { MayStart = false };
    private readonly Dictionary<string, RadioButton> _nav = [];
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(1000) };
    private readonly List<Action<EngineState>> _sync = []; // brings the page in step with the engine
    private EngineState? _state;
    private string _page = "";

    public MainWindow(string page)
    {
        InitializeComponent();
        (string Id, string Name, string Glyph)[] pages =
        [
            ("home", "Home", "\uE80F"), ("microphones", "Microphones", "\uE720"), ("voice", "My voice", "\uE77B"), ("translation", "Translation", "\uE774"), ("notes", "Notes", "\uE70B"),
            ("models", "AI models", "\uE896"), ("camera", "Camera", "\uE722"), ("apps", "Apps", "\uE71D"), ("shortcuts", "Shortcuts", "\uE765"), ("about", "About", "\uE946"),
        ];
        Nav.Children.Add(Line(new Image { Source = new BitmapImage(new Uri("pack://application:,,,/logo.png")), Width = 30, Height = 30, Margin = new Thickness(0, 0, 10, 0) },
            Text("MicPilot", 17, bold: true).With(t => t.VerticalAlignment = VerticalAlignment.Center)).With(l => l.Margin = new Thickness(10, 4, 0, 18)));
        foreach (var (id, name, glyph) in pages)
        {
            var b = new RadioButton { Content = name, Tag = glyph, GroupName = "nav", Style = (Style)FindResource("Nav") };
            b.Checked += (_, _) => Show(id);
            _nav[id] = b;
            Nav.Children.Add(b);
        }
        BuildStrip();
        _engine.StateChanged += s => Dispatcher.BeginInvoke(() => Take(s));
        _tick.Tick += (_, _) => Watch();
        SourceInitialized += (_, _) => PaintFrame();
        Loaded += (_, _) => { _engine.Start(); _tick.Start(); };
        IsVisibleChanged += (_, _) => Watch();
        StateChanged += (_, _) => Watch();
        Closing += (_, _) => { Leave(); Send(Command.WatchMics, bool.FalseString); Thread.Sleep(80); };
        _nav[page].IsChecked = true;
    }

    public void Open(string page)
    {
        _nav[page].IsChecked = true;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true; Topmost = false;
    }

    private void Send(string name, string? value = null) => _ = _engine.SendAsync(name, value);
    private static void Start(string what) { try { Process.Start(new ProcessStartInfo(what) { UseShellExecute = true }); } catch (Exception ex) when (ex is Win32Exception or FileNotFoundException) { } }

    /// <summary>Levels only while someone can see them. Only the microphone page opens the mics for that.</summary>
    private void Watch()
    {
        bool seen = IsVisible && WindowState != WindowState.Minimized;
        Send(Command.WatchMics, !seen ? bool.FalseString : _page == "microphones" ? "Open" : bool.TrueString);
        if (seen && _page is "apps") Send(Command.Apps);
        if (seen && _page is "translation") Send(Command.Said);
    }

    private void Take(EngineState? s)
    {
        _state = s;
        IsEnabled = true;
        SyncStrip(s);
        Page.IsEnabled = s is not null;
        if (s is null) return;
        ((App)Application.Current).Use(s.Look);
        foreach (var f in _sync) f(s);
    }

    private void Show(string page)
    {
        Leave();
        _page = page;
        _sync.Clear();
        _onClose = null;
        var body = new StackPanel { MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (UIElement e in page switch
        {
            "microphones" => Microphones(), "voice" => Voice(), "translation" => Translation(), "notes" => Notes(), "models" => Models(), "camera" => CameraPage(), "apps" => Apps(), "shortcuts" => Shortcuts(), "about" => About(), _ => Home(),
        }) body.Children.Add(e);
        Page.Content = body;
        Scroll.ScrollToTop();
        if (_state is { } s) foreach (var f in _sync) f(s);
        Watch();
    }

    private Action? _onClose; // tidies up the page that is left
    private void Leave() { _onClose?.Invoke(); _onClose = null; }

    /// <summary>Asks inside the window; the answer no is always there.</summary>
    private void Question(string title, string text, string yes, Action done)
    {
        void Close() => Ask.Visibility = Visibility.Collapsed;
        var box = new StackPanel();
        box.Children.Add(Text(title, 17, bold: true));
        box.Children.Add(Text(text, 14, "Soft").With(t => { t.Margin = new Thickness(0, 10, 0, 20); t.LineHeight = 21; }));
        Button ok = Button(yes, () => { Close(); done(); }, strong: true);
        box.Children.Add(Line(ok, Button("Not now", Close)).With(l => l.HorizontalAlignment = HorizontalAlignment.Right));
        AskBox.Child = box;
        Ask.Visibility = Visibility.Visible;
        ok.Focus();
    }

    // ---- the strip on top: what the others hear right now ----

    private readonly Button _micButton = new() { Width = 60, Height = 60, Padding = new Thickness(0), Margin = new Thickness(0, 0, 18, 0) };
    private readonly TextBlock _micGlyph = Icon("\uE720", 24, "OnLive"), _word = Text("Connecting", 22, bold: true), _mic = Text("", 13, "Soft");
    private readonly Meter _meter = new() { Height = 14, Margin = new Thickness(0, 9, 0, 0) };
    private Action<int> _showMode = _ => { };

    private void BuildStrip()
    {
        System.Windows.Automation.AutomationProperties.SetName(_micButton, "Mute or unmute");
        _micButton.Template = (ControlTemplate)System.Windows.Markup.XamlReader.Parse("<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Button'><Grid><Ellipse Fill='{TemplateBinding Background}'/><ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/></Grid></ControlTemplate>");
        _micButton.Content = _micGlyph;
        _micButton.Click += (_, _) => Send(Command.ToggleMute);
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var middle = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 26, 0) };
        middle.Children.Add(Line(_word, _mic.With(t => { t.Margin = new Thickness(12, 0, 0, 3); t.VerticalAlignment = VerticalAlignment.Bottom; })));
        middle.Children.Add(_meter);
        Border mode = Choice("Talk mode", ["Toggle", "Push-to-talk"], i => Send(Command.Mode, i == 0 ? nameof(TalkMode.Toggle) : nameof(TalkMode.PushToTalk)), out _showMode);
        mode.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(middle, 1);
        Grid.SetColumn(mode, 2);
        g.Children.Add(_micButton); g.Children.Add(middle); g.Children.Add(mode);
        Strip.Child = g;
    }

    private void SyncStrip(EngineState? s)
    {
        (string word, string brush, string on) = s switch
        {
            null => ("Connecting", "Track", "Text"),
            { Muted: true } => ("Muted", "Stop", "OnStop"),
            { Mode: TalkMode.PushToTalk, Open: false } => ("Hold to talk", "Wait", "OnLive"),
            { Idle: true } => ("On", "Live", "OnLive"),
            { ActiveId: null } => ("No microphone", "Track", "Text"),
            _ => ("Live", "Live", "OnLive"),
        };
        _word.Text = word;
        _micButton.Paint(BackgroundProperty, brush);
        _micGlyph.Text = s?.Muted == true ? "\uF781" : "\uE720";
        _micGlyph.Paint(TextBlock.ForegroundProperty, on);
        _mic.Text = s switch
        {
            null => "starting the audio", { Muted: true } => $"{s.ToggleHotkey} to speak", { Mode: TalkMode.PushToTalk, Open: false } => s.ToggleHotkey,
            { Idle: true } => "no app is using a microphone", _ => Short(s.Mics.FirstOrDefault(m => m.Id == s.ActiveId)?.Name ?? ""),
        };
        _meter.Set(s is { Idle: false, Muted: false } ? s.Meters?.FirstOrDefault(m => m.Id == s.ActiveId)?.Db : null);
        _showMode(s?.Mode == TalkMode.PushToTalk ? 1 : 0);
    }

    // ---- window frame ----

    public void PaintFrame()
    {
        nint h = new WindowInteropHelper(this).Handle;
        if (h == 0) return;
        Color c = ((SolidColorBrush)Application.Current.Resources["Back"]).Color;
        int dark = App.Dark ? 1 : 0, caption = c.R | c.G << 8 | c.B << 16;
        DwmSetWindowAttribute(h, 20, dark, 4);
        DwmSetWindowAttribute(h, 35, caption, 4); // the title bar belongs to the page
    }

    [LibraryImport("dwmapi")] private static partial int DwmSetWindowAttribute(nint window, int attribute, in int value, int size);
}
