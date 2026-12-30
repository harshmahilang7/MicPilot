using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using MultiMic.Core;

namespace MultiMic.Window;

/// <summary>The window. Started by the tray icon, optionally with the page to show.</summary>
public partial class App : Application
{
    public static readonly string[] Pages = ["home", "microphones", "voice", "translation", "notes", "models", "camera", "apps", "shortcuts", "about"];
    private Mutex? _single;

    protected override void OnStartup(StartupEventArgs e)
    {
        string page = e.Args.FirstOrDefault(a => Pages.Contains(a)) ?? "home";
        _single = new Mutex(true, @"Local\MicPilot.Window", out bool first);
        EventWaitHandle[] show = [.. Pages.Select(p => new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\MicPilot.Window." + p))];
        if (!first) { show[Array.IndexOf(Pages, page)].Set(); Shutdown(); return; } // the open one comes to the front

        WindowsSession.NoErrorBoxes();
        Paint();
        SystemEvents.UserPreferenceChanged += (_, _) => Dispatcher.BeginInvoke(Paint);
        var window = new MainWindow(page);
        window.Show();
        new Thread(() => { while (true) { int i = WaitHandle.WaitAny(show); Dispatcher.BeginInvoke(() => window.Open(Pages[i])); } }) { IsBackground = true }.Start();
    }

    private static LookChoice _look = Settings.Load(Settings.DefaultPath).Look; // known before the engine answers, so nothing flashes
    public static bool Dark => !Look.IsLight(_look);

    public void Use(LookChoice look) { if (look != _look) { _look = look; Paint(); } }

    private void Paint()
    {
        void Set(string name, string dark, string light)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(Dark ? dark : light));
            brush.Freeze();
            Resources[name] = brush;
        }
        // The three colours that mean something are those of the tray icon.
        Set("Live", "#3DDC84", "#10803F"); Set("OnLive", "#0B1F14", "#FFFFFF"); Set("Stop", "#FF6B6B", "#C42B1C"); Set("OnStop", "#2A0D0D", "#FFFFFF"); Set("Wait", "#FFC83D", "#8A5A00");
        Set("Back", "#131519", "#F3F4F6"); Set("Panel", "#1B1E24", "#FFFFFF"); Set("Hover", "#20242B", "#E9EBEF"); Set("Chosen", "#2B303A", "#E1E4EA");
        Set("Line", "#2A2F38", "#DEE2E8"); Set("Track", "#454C59", "#B9C0CB"); Set("Knob", "#E9ECF1", "#FFFFFF"); Set("Text", "#EDEFF3", "#171A20"); Set("Soft", "#9AA4B4", "#59626F");
        foreach (System.Windows.Window w in Windows) (w as MainWindow)?.PaintFrame();
    }
}
