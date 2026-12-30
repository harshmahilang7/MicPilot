using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace MultiMic.App;

public enum RowKind { Plain, Head, Switch, Choice, More }

/// <summary>How a row of the menu looks; kept in its Tag.</summary>
public sealed class Row(RowKind kind, string glyph = "")
{
    public RowKind Kind => kind;
    public string Glyph => glyph;
    /// <summary>Second line of the head, or a remark at the right.</summary>
    public string Note { get; set; } = "";
    public Color Mark { get; set; }
}

/// <summary>Opens beside the taskbar like the panels of Windows, where a plain menu would cover it.</summary>
public sealed class TrayMenu : ContextMenuStrip
{
    protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified)
    {
        Point mouse = Cursor.Position;
        Screen screen = Screen.FromPoint(mouse);
        Rectangle free = screen.WorkingArea;
        int gap = 8 * DeviceDpi / 96;
        if (free == screen.Bounds) free.Height -= 48 * DeviceDpi / 96; // the taskbar hides itself, but is there now
        if (!free.Contains(mouse))
        {
            x = Math.Clamp(mouse.X - width / 2, free.Left + gap, Math.Max(free.Left + gap, free.Right - width - gap));
            y = Math.Clamp(mouse.Y - height, free.Top + gap, Math.Max(free.Top + gap, free.Bottom - height - gap));
            specified |= BoundsSpecified.Location;
        }
        base.SetBoundsCore(x, y, width, height, specified);
    }
}

/// <summary>Draws the tray menu in the look of the MicPilot window: icons, switches, round corners.</summary>
public sealed partial class MenuLook : ToolStripRenderer, IDisposable
{
    private const int Width = 316, RowHeight = 36, HeadHeight = 58;
    // Sharp text needs the exact size in pixels of the screen; scaled afterwards it becomes a blur.
    private readonly Dictionary<(string, float), Font> _fonts = [];
    private Font Sized(string family, float pixels) => _fonts.TryGetValue((family, pixels), out Font? f) ? f : _fonts[(family, pixels)] = new Font(family, pixels, GraphicsUnit.Pixel);
    private static readonly (string, float) Plain = ("Segoe UI", 14), Strong = ("Segoe UI Semibold", 15), Small = ("Segoe UI", 12.5f), Icons = ("Segoe Fluent Icons", 16);
    private Color _behind;
    private float _scale = 1;

    public static bool Light { get; set; }
    private static Color Back => Light ? Color.FromArgb(252, 252, 253) : Color.FromArgb(27, 30, 36);
    private static Color Hover => Light ? Color.FromArgb(236, 239, 243) : Color.FromArgb(42, 47, 57);
    private static Color Text => Light ? Color.FromArgb(23, 26, 32) : Color.FromArgb(245, 246, 249);
    private static Color Soft => Light ? Color.FromArgb(89, 98, 111) : Color.FromArgb(182, 190, 204);
    private static Color Rule => Light ? Color.FromArgb(226, 229, 234) : Color.FromArgb(46, 51, 61);
    private static Color Off => Light ? Color.FromArgb(176, 183, 194) : Color.FromArgb(74, 82, 97);
    public static Color Live => Light ? Color.FromArgb(16, 128, 63) : Color.FromArgb(61, 220, 132);
    public static Color Muted => Light ? Color.FromArgb(196, 43, 28) : Color.FromArgb(255, 107, 107);
    public static Color Wait => Light ? Color.FromArgb(176, 112, 0) : Color.FromArgb(255, 200, 61);

    public void Dispose() { foreach (Font f in _fonts.Values) f.Dispose(); _fonts.Clear(); }

    public void Dress(ToolStripDropDownMenu menu)
    {
        menu.Renderer = this;
        menu.ShowImageMargin = false;
        menu.ShowCheckMargin = false;
        menu.BackColor = Back;
        menu.Opening += (_, _) =>
        {
            menu.BackColor = Back;
            int round = 2, border = ColorTranslator.ToWin32(Rule);
            DwmSetWindowAttribute(menu.Handle, 33, round, sizeof(int));
            DwmSetWindowAttribute(menu.Handle, 34, border, sizeof(int));
            Measure(menu);
        };
    }

    /// <summary>For the screen it opens on.</summary>
    public static void Measure(ToolStripDropDownMenu menu)
    {
        float k = menu.DeviceDpi / 96f;
        menu.SuspendLayout();
        menu.Padding = new Padding(0, (int)(6 * k), 0, (int)(6 * k));
        foreach (ToolStripItem item in menu.Items)
        {
            item.AutoSize = false;
            item.Margin = Padding.Empty;
            item.Size = new Size((int)(Width * k), (int)((item is ToolStripSeparator ? 11 : item.Tag is Row { Kind: RowKind.Head } ? HeadHeight : RowHeight) * k));
        }
        menu.MinimumSize = new Size((int)(Width * k), 0); // it would only be as wide as its own idea of the text
        menu.ResumeLayout();
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) => e.Graphics.Clear(Back);
    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { } // Windows draws it
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) { } // all of a row is drawn below
    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) { }
    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) { }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        float k = e.Item.Owner!.DeviceDpi / 96f;
        using var pen = new Pen(Rule);
        e.Graphics.DrawLine(pen, 16 * k, e.Item.Height / 2, e.Item.Width - 16 * k, e.Item.Height / 2);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        Graphics g = e.Graphics;
        var item = (ToolStripMenuItem)e.Item;
        Row row = item.Tag as Row ?? new Row(RowKind.Plain);
        float k = item.Owner!.DeviceDpi / 96f, width = item.Width / k, height = item.Height / k, middle = height / 2;
        GraphicsState before = g.Save();
        g.ScaleTransform(k, k);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        (_behind, _scale) = (Back, k);
        if (item.Enabled && (item.Selected || item.DropDown.Visible && item.HasDropDownItems))
        {
            using GraphicsPath pill = Round(6, 1, width - 12, height - 2, 7);
            using var hover = new SolidBrush(Hover);
            g.FillPath(hover, pill);
            _behind = Hover;
        }
        Color faint = Light ? Color.FromArgb(150, 157, 168) : Color.FromArgb(112, 120, 135), ink = item.Enabled ? Text : faint, quiet = item.Enabled ? Soft : faint;
        float right = width - 18, left = row.Glyph == "" && row.Kind != RowKind.Head ? 18 : 50;
        switch (row.Kind)
        {
            case RowKind.Head:
                using (var disc = new SolidBrush(Color.FromArgb(38, row.Mark))) g.FillEllipse(disc, 14, middle - 17, 34, 34);
                GraphicsState at = g.Save();
                g.TranslateTransform(21, middle - 10);
                g.ScaleTransform(1.25f, 1.25f);
                Logo.Draw(g, row.Mark);
                g.Restore(at);
                Write(g, item.Text!, Strong, ink, 60, middle - 10, right - 24);
                Write(g, row.Note, Small, quiet, 60, middle + 10, right - 24);
                Glyph(g, "\uE76C", quiet, right - 6, middle, .7f);
                break;
            case RowKind.Switch:
                using (GraphicsPath track = Round(right - 34, middle - 9, 34, 18, 9))
                using (var fill = new SolidBrush(item.Checked ? item.Enabled ? row.Mark.IsEmpty ? Live : row.Mark : Color.FromArgb(110, Live) : item.Enabled ? Off : Color.FromArgb(90, Off))) g.FillPath(fill, track);
                using (var knob = new SolidBrush(item.Checked && !Light ? Color.FromArgb(18, 22, 27) : Color.White)) g.FillEllipse(knob, item.Checked ? right - 15 : right - 31, middle - 6, 12, 12);
                right -= 44;
                break;
            case RowKind.Choice:
                if (item.Checked) Glyph(g, "\uE73E", Live, right - 8, middle, .95f);
                right -= 28;
                break;
            case RowKind.More:
                Glyph(g, "\uE76C", quiet, right - 6, middle, .7f);
                right -= 20;
                break;
        }
        if (row.Kind != RowKind.Head)
        {
            if (row.Glyph != "") Glyph(g, row.Glyph, item.Enabled ? Soft : quiet, 29, middle, 1);
            string note = item.ShortcutKeyDisplayString is { Length: > 0 } key ? key : row.Note;
            if (note != "")
            {
                float wide = Math.Min(TextRenderer.MeasureText(note, Sized(Small.Item1, Small.Item2 * k), Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width / k + 1, 130);
                Write(g, note, Small, quiet, right - wide, middle, right + 2);
                right -= wide + 8;
            }
            Write(g, item.Text!, Plain, ink, left, middle, right);
        }
        g.Restore(before);
    }

    private void Write(Graphics g, string text, (string Family, float Size) font, Color color, float x, float middle, float end) =>
        Draw(g, text, font, color, new RectangleF(x, middle - 13, Math.Max(1, end - x), 26), TextFormatFlags.Left | TextFormatFlags.EndEllipsis);

    private void Glyph(Graphics g, string glyph, Color color, float x, float y, float size) =>
        Draw(g, glyph, (Icons.Item1, Icons.Item2 * size), color, new RectangleF(x - 16, y - 16, 32, 32), TextFormatFlags.HorizontalCenter);

    /// <summary>With the text of Windows itself (ClearType), which stays sharp also when bright on dark.</summary>
    private void Draw(Graphics g, string text, (string Family, float Size) font, Color color, RectangleF at, TextFormatFlags how)
    {
        GraphicsState before = g.Save();
        g.ScaleTransform(1 / _scale, 1 / _scale); // only the place of the row is left
        var place = Rectangle.Round(new RectangleF(at.X * _scale, at.Y * _scale, at.Width * _scale, at.Height * _scale));
        TextRenderer.DrawText(g, text, Sized(font.Family, font.Size * _scale), place, color, _behind,
            how | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsTranslateTransform);
        g.Restore(before);
    }

    private static GraphicsPath Round(float x, float y, float w, float h, float r)
    {
        var p = new GraphicsPath();
        float d = 2 * r;
        p.AddArc(x, y, d, d, 180, 90); p.AddArc(x + w - d, y, d, d, 270, 90); p.AddArc(x + w - d, y + h - d, d, d, 0, 90); p.AddArc(x, y + h - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    [LibraryImport("dwmapi")] private static partial int DwmSetWindowAttribute(nint window, int attribute, in int value, int size);
}
