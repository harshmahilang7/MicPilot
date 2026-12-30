using System.Drawing.Drawing2D;

namespace MultiMic.App;

/// <summary>
/// The microphone of the logo (assets/micpilot.png) for the tray icon and the messages, on the pixels of 16.
/// </summary>
public static class Logo
{
    public static void Draw(Graphics g, Color color, bool struck = false)
    {
        using GraphicsPath capsule = Round(5, 0, 6, 10, 3);
        using var solid = new SolidBrush(color);
        g.FillPath(solid, capsule);
        using var arc = new Pen(color, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(arc, 2.6f, 2.1f, 10.8f, 10.8f, 14, 152);
        g.FillRectangle(solid, 7, 12.5f, 2, 3.5f); // the stand, on whole pixels so that it is not a blur
        if (!struck) return;
        g.CompositingMode = CompositingMode.SourceCopy;
        using (var gap = new Pen(Color.Transparent, 2.6f)) g.DrawLine(gap, 2.4f, 1.6f, 14, 13.6f);
        g.CompositingMode = CompositingMode.SourceOver;
        using var stroke = new Pen(color, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(stroke, 2.4f, 1.6f, 14, 13.6f);
    }

    private static GraphicsPath Round(float x, float y, float w, float h, float r)
    {
        var p = new GraphicsPath();
        float d = 2 * r;
        p.AddArc(x, y, d, d, 180, 90); p.AddArc(x + w - d, y, d, d, 270, 90); p.AddArc(x + w - d, y + h - d, d, d, 0, 90); p.AddArc(x, y + h - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}
