using System.Drawing.Drawing2D;
using System.Drawing.Text;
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
    private readonly Font _text, _strong, _small, _icons;

    public static bool Light { get; set; }
    private static Color Back => Light ? Color.FromArgb(252, 252, 253) : Color.FromArgb(27, 30, 36);
    private static Color Hover => Light ? Color.FromArgb(236, 239, 243) : Color.FromArgb(42, 47, 57);
    private static Color Text => Light ? Color.FromArgb(23, 26, 32) : Color.FromArgb(237, 239, 243);
    private static Color Soft => Light ? Color.FromArgb(89, 98, 111) : Color.FromArgb(150, 159, 175);
    private static Color Rule => Light ? Color.FromArgb(226, 229, 234) : Color.FromArgb(46, 51, 61);
    private static Color Off => Light ? Color.FromArgb(176, 183, 194) : Color.FromArgb(74, 82, 97);
    public static Color Live => Light ? Color.FromArgb(16, 128, 63) : Color.FromArgb(61, 220, 132);
    public static Color Muted => Light ? Color.FromArgb(196, 43, 28) : Color.FromArgb(255, 107, 107);
    public static Color Wait => Light ? Color.FromArgb(176, 112, 0) : Color.FromArgb(255, 200, 61);

    public MenuLook()
    {
        // In pixels, because the rows are measured in them too.
        _text = new Font("Segoe UI", 13.5f, GraphicsUnit.Pixel);
        _strong = new Font("Segoe UI Semibold", 15, GraphicsUnit.Pixel);
        _small = new Font("Segoe UI", 12, GraphicsUnit.Pixel);
        _icons = new Font("Segoe Fluent Icons", 16, GraphicsUnit.Pixel);
    }

    public void Dispose() { _text.Dispose(); _strong.Dispose(); _small.Dispose(); _icons.Dispose(); }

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
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        if (item.Enabled && (item.Selected || item.DropDown.Visible && item.HasDropDownItems))
        {
            using GraphicsPath pill = Round(6, 1, width - 12, height - 2, 7);
            using var hover = new SolidBrush(Hover);
            g.FillPath(hover, pill);
        }
        Color ink = item.Enabled ? Text : Color.FromArgb(120, Soft), quiet = item.Enabled ? Soft : Color.FromArgb(110, Soft);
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
                Write(g, item.Text!, _strong, ink, 60, middle - 10, right - 24);
                Write(g, row.Note, _small, quiet, 60, middle + 10, right - 24);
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
                float wide = Math.Min(g.MeasureString(note, _small).Width, 130);
                Write(g, note, _small, quiet, right - wide, middle, right + 2);
                right -= wide + 8;
            }
            Write(g, item.Text!, _text, ink, left, middle, right);
        }
        g.Restore(before);
    }

    private static void Write(Graphics g, string text, Font font, Color color, float x, float middle, float end)
    {
        using var brush = new SolidBrush(color);
        using var how = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter, LineAlignment = StringAlignment.Center };
        g.DrawString(text, font, brush, new RectangleF(x, middle - 13, Math.Max(1, end - x), 26), how);
    }

    private void Glyph(Graphics g, string glyph, Color color, float x, float y, float size)
    {
        using var brush = new SolidBrush(color);
        using var how = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        GraphicsState before = g.Save();
        g.TranslateTransform(x, y + 1);
        g.ScaleTransform(size, size);
        g.DrawString(glyph, _icons, brush, 0, 0, how);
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
