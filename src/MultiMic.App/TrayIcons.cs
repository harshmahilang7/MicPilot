using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace MultiMic.App;

public enum TrayStatus { Live, Muted, Waiting, Error }

/// <summary>Draws the tray icon at the exact size Windows needs. Shape as well as colour differs per state.</summary>
public static partial class TrayIcons
{
    private static readonly Dictionary<(TrayStatus, int, bool), Icon> Cache = [];

    public static Icon Get(TrayStatus status, int size, bool lightTaskbar)
    {
        if (Cache.TryGetValue((status, size, lightTaskbar), out Icon? icon)) return icon;
        using Bitmap bitmap = Draw(status, size, lightTaskbar);
        nint handle = bitmap.GetHicon();
        try
        {
            using Icon borrowed = Icon.FromHandle(handle);
            return Cache[(status, size, lightTaskbar)] = (Icon)borrowed.Clone();
        }
        finally { DestroyIcon(handle); }
    }

    public static Bitmap Draw(TrayStatus status, int size, bool lightTaskbar)
    {
        Color accent = status switch
        {
            TrayStatus.Live => lightTaskbar ? Color.FromArgb(16, 124, 65) : Color.FromArgb(61, 220, 132),
            TrayStatus.Muted => lightTaskbar ? Color.FromArgb(196, 43, 28) : Color.FromArgb(255, 107, 107),
            TrayStatus.Waiting => lightTaskbar ? Color.FromArgb(176, 112, 0) : Color.FromArgb(255, 200, 61),
            _ => Color.FromArgb(140, 140, 140),
        };
        var bitmap = new Bitmap(size, size);
        using Graphics g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.ScaleTransform(size / 16f, size / 16f);
        Logo.Draw(g, accent, struck: status is TrayStatus.Muted or TrayStatus.Error);
        return bitmap;
    }

    [LibraryImport("user32.dll")]
    private static partial int DestroyIcon(nint icon);
}
