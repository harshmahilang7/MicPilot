using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace MultiMic.App;

public enum ToastKind { Live, Muted, Notice }

/// <summary>A short message of our own above the clock. Never takes the keyboard away from the app in use.</summary>
public sealed partial class Toast : Form
{
    private static Toast? _shown;
    /// <summary>Set from the look the user chose.</summary>
    public static bool Light { get; set; }
    private readonly string _title, _text;
    private readonly ToastKind _kind;
    private readonly System.Windows.Forms.Timer _timer = new();

    public static void Show(string title, string text, ToastKind kind, int ms)
    {
        _shown?.Close();
        _shown = new Toast(title, text, kind, ms);
        _shown.FormClosed += (s, _) => { if (_shown == s) _shown = null; };
        _shown.Show();
    }

    private Toast(string title, string text, ToastKind kind, int ms)
    {
        (_title, _text, _kind) = (title, text, kind);
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        DoubleBuffered = true;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Light ? Color.White : Color.FromArgb(27, 30, 36);
        Rectangle area = Screen.FromPoint(Cursor.Position).WorkingArea;
        float k = DeviceDpi / 96f;
        using Graphics g = CreateGraphics();
        int width = (int)((text.Length == 0 ? 260 : 380) * k), inner = width - (int)(84 * k);
        int height = (int)(34 * k) + (int)g.MeasureString(_title, TitleFont, inner).Height + (text.Length == 0 ? 0 : (int)(4 * k) + (int)g.MeasureString(_text, TextFont, inner).Height);
        Bounds = new Rectangle(area.Right - width - (int)(16 * k), area.Bottom - height - (int)(16 * k), width, height);
        Click += (_, _) => Close();
        _timer.Interval = ms;
        _timer.Tick += (_, _) => { if (!Bounds.Contains(Cursor.Position)) Close(); }; // stays while it is being read
        _timer.Start();
    }

    private Font TitleFont { get; } = new("Segoe UI Semibold", 10.5f);
    private Font TextFont { get; } = new("Segoe UI", 9.5f);
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams { get { CreateParams p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x80 | 0x8; return p; } } // no activation, not in Alt+Tab, on top

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = 2;
        DwmSetWindowAttribute(Handle, 33, round, sizeof(int)); // rounded, with the shadow of Windows 11
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        float k = DeviceDpi / 96f;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        Color state = (_kind, Light) switch
        {
            (ToastKind.Live, false) => Color.FromArgb(61, 220, 132), (ToastKind.Live, true) => Color.FromArgb(16, 128, 63),
            (ToastKind.Muted, false) => Color.FromArgb(255, 107, 107), (ToastKind.Muted, true) => Color.FromArgb(196, 43, 28),
            (_, false) => Color.FromArgb(255, 200, 61), _ => Color.FromArgb(154, 100, 0),
        };
        GraphicsState before = g.Save();
        float size = 34 * k;
        using (var mark = new Bitmap((int)size, (int)size)) // apart, because a struck microphone has a gap in it
        {
            using (Graphics m = Graphics.FromImage(mark))
            {
                m.SmoothingMode = SmoothingMode.AntiAlias;
                m.PixelOffsetMode = PixelOffsetMode.HighQuality;
                m.ScaleTransform(size / 16, size / 16);
                Logo.Draw(m, state, struck: _kind == ToastKind.Muted);
            }
            g.DrawImageUnscaled(mark, (int)(17 * k), (int)((Height - size) / 2));
        }
        g.Restore(before);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        float x = 66 * k, y = 16 * k, inner = Width - 84 * k;
        using SolidBrush bright = new(Light ? Color.FromArgb(23, 26, 32) : Color.FromArgb(237, 239, 243)), soft = new(Light ? Color.FromArgb(89, 98, 111) : Color.FromArgb(166, 175, 190));
        float high = g.MeasureString(_title, TitleFont, (int)inner).Height;
        g.DrawString(_title, TitleFont, bright, new RectangleF(x, y, inner, high));
        if (_text.Length > 0) g.DrawString(_text, TextFont, soft, new RectangleF(x, y + high + 3 * k, inner, Height));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _timer.Dispose(); TitleFont.Dispose(); TextFont.Dispose(); }
        base.Dispose(disposing);
    }

    [LibraryImport("dwmapi")] private static partial int DwmSetWindowAttribute(nint window, int attribute, in int value, int size);
}
