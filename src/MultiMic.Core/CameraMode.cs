namespace MultiMic.Core;

/// <summary>A size and speed of the camera's picture. Shared as text with the camera programs, which are C++.</summary>
public sealed record CameraMode(int Width, int Height, int Rate)
{
    private static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "MicPilot");

    public string Name => Height switch { 4320 => "8K", 2160 => "4K", _ => $"{Height}p" };

    /// <summary>"3840 2160 30"; zeros mean automatic.</summary>
    public static CameraMode? Parse(string? text)
    {
        int[] n = [.. (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(p => int.TryParse(p, out int v) ? v : -1)];
        return n is [>= 0 and <= 8192, >= 0 and <= 8192, >= 0 and <= 120] ? new(n[0], n[1], n[2]) : null;
    }

    /// <summary>What the camera can do, the largest first.</summary>
    public static CameraMode[] Known()
    {
        try { return [.. File.ReadLines(Path.Combine(Folder, "camera.txt")).Select(Parse).OfType<CameraMode>().Where(m => m is { Width: > 0, Height: > 0, Rate: > 0 })]; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    public static void Choose(CameraMode mode)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Path.Combine(Folder, "choice.txt"), $"{mode.Width} {mode.Height} {mode.Rate}\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Sizes worth choosing in a call: wide pictures from 720 rows on.</summary>
    public static CameraMode[] Sizes(CameraMode[] modes) => [.. modes.Where(m => m.Height >= 720 && Math.Abs((double)m.Width / m.Height - 16 / 9.0) < 0.02).DistinctBy(m => m.Height)];

    public static int[] Rates(CameraMode[] modes, int width, int height) =>
        [.. modes.Where(m => m.Rate >= 24 && (width == 0 ? m.Height >= 720 : m.Width == width && m.Height == height)).Select(m => m.Rate).Distinct().Order()];
}
