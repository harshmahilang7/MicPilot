namespace MultiMic.Engine;

/// <summary>
/// What happened and how long it took, on the console and, for the running app, in a file of at
/// most 1 MB plus one older one. Never what was said.
/// </summary>
public static class Log
{
    private const long Longest = 1_000_000;
    private static readonly Lock Gate = new();
    private static string? _path;

    /// <summary>Also writes to this file from now on.</summary>
    public static void ToFile(string path) { lock (Gate) _path = path; }

    public static void Write(string message)
    {
        string line = $"{DateTime.Now:HH:mm:ss.fff}  {message}";
        lock (Gate)
        {
            Console.WriteLine(line);
            if (_path is null) return;
            try
            {
                if (File.Exists(_path) && new FileInfo(_path).Length > Longest) File.Move(_path, _path + ".old", overwrite: true);
                File.AppendAllText(_path, $"{DateTime.Now:yyyy-MM-dd} {line}{Environment.NewLine}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* logging must never disturb the sound */ }
        }
    }
}
