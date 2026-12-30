using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using MultiMic.Core;

namespace MultiMic.Engine;

/// <summary>
/// Fetches the AI parts while everything else goes on. Several pieces at once, because one connection
/// is often slow; what is there stays, so it goes on after a lost connection or a restart of the PC.
/// </summary>
public sealed class AiDownloader(Func<string> folder, Action changed) : IDisposable
{
    private const int PieceSize = 8 << 20, Lines = 6;
    public static bool Nvidia => File.Exists(Path.Combine(Environment.SystemDirectory, "nvcuda.dll"));

    private readonly Lock _gate = new();
    private readonly List<string> _wanted = [];
    private readonly Dictionary<string, string> _problems = [];
    private CancellationTokenSource? _stop;
    private Task _work = Task.CompletedTask;
    private AiPart[]? _shown;
    private long _all, _done;
    private volatile bool _disposed;

    public string[] Wanted { get { lock (_gate) return [.. _wanted]; } }

    public AiPart[] Parts
    {
        get
        {
            lock (_gate)
            {
                // What is on disk only changes when something was fetched.
                _shown ??= [.. AiParts.All.Where(p => p != AiParts.Hindi || Nvidia).Select(p => new AiPart(p, AiParts.Missing(p, folder(), Nvidia).Sum(f => f.Size), null, null))];
                return [.. _shown.Select(p => p with
                {
                    Percent = !_wanted.Contains(p.Name) ? null : _wanted[0] != p.Name || _all == 0 ? 0 : (int)Math.Min(99, 100 * Interlocked.Read(ref _done) / _all),
                    Problem = _problems.GetValueOrDefault(p.Name),
                })];
            }
        }
    }

    public void Get(string part)
    {
        lock (_gate)
        {
            if (!AiParts.All.Contains(part) || _wanted.Contains(part) || _disposed || part == AiParts.Hindi && !Nvidia) return;
            _problems.Remove(part);
            _wanted.Add(part);
            if (_wanted.Count == 1) { _stop = new(); CancellationToken stop = _stop.Token; _work = _work.ContinueWith(_ => WorkAsync(stop), TaskScheduler.Default).Unwrap(); }
        }
        changed();
    }

    /// <summary>What is fetched already is kept for the next time.</summary>
    public void Cancel(string part)
    {
        lock (_gate)
        {
            int at = _wanted.IndexOf(part);
            if (at < 0) return;
            _wanted.RemoveAt(at);
            if (at == 0) { _stop?.Cancel(); if (_wanted.Count > 0) { _stop = new(); CancellationToken stop = _stop.Token; _work = _work.ContinueWith(_ => WorkAsync(stop), TaskScheduler.Default).Unwrap(); } }
        }
        changed();
    }

    private async Task WorkAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            string part;
            lock (_gate) { if (_wanted.Count == 0) return; part = _wanted[0]; }
            string? problem = null;
            try { await FetchAsync(part, stop); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or InvalidDataException or OperationCanceledException)
            {
                problem = ex is InvalidDataException or UnauthorizedAccessException || ex.Message.StartsWith("Needs ") ? ex.Message : "The connection was lost. Try again, it goes on where it stopped.";
                Log.Write($"AI parts: {part}: {ex.Message}");
            }
            lock (_gate)
            {
                if (stop.IsCancellationRequested) return;
                _wanted.Remove(part);
                _shown = null;
                if (problem is not null) _problems[part] = problem;
                (_all, _done) = (0, 0);
            }
            if (problem is null) Log.Write($"AI parts: {part} is ready");
            changed();
        }
    }

    private async Task FetchAsync(string part, CancellationToken stop)
    {
        string root = folder();
        Directory.CreateDirectory(root);
        AiFile[] files = AiParts.Missing(part, root, Nvidia);
        Interlocked.Exchange(ref _done, 0);
        Interlocked.Exchange(ref _all, files.Sum(f => f.Size));
        long free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(root))!).AvailableFreeSpace, need = files.Sum(f => f.Proof is null ? f.Size : f.Size * 3) - files.Sum(f => Partial(root, f));
        if (free < need + (1L << 30)) throw new IOException($"Needs {need / 1e9 + 1:F1} GB of free space on {Path.GetPathRoot(root)}");
        using var http = new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = Lines, ConnectTimeout = TimeSpan.FromSeconds(20) }) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("MicPilot");
        foreach (AiFile file in files)
        {
            string loaded = LoadedPath(root, file);
            await LoadAsync(http, file, loaded, stop);
            if (file.Proof is null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, file.To))!);
                File.Move(loaded, Path.Combine(root, file.To), overwrite: true);
            }
            else { Unpack(loaded, root, file); File.Delete(loaded); }
            File.Delete(loaded + ".have");
        }
    }

    private static string LoadedPath(string root, AiFile file) => Path.Combine(root, file.Hash[..16] + ".part");
    private static long Partial(string root, AiFile file) => File.Exists(LoadedPath(root, file) + ".have") ? File.ReadAllBytes(LoadedPath(root, file) + ".have").Count(b => b == 1) * (long)PieceSize : 0;

    private async Task LoadAsync(HttpClient http, AiFile file, string path, CancellationToken stop)
    {
        int count = (int)((file.Size + PieceSize - 1) / PieceSize);
        // One byte for each piece that is on disk.
        byte[] have = File.Exists(path) && File.Exists(path + ".have") && await File.ReadAllBytesAsync(path + ".have", stop) is { } old && old.Length == count ? old : new byte[count];
        long Length(int i) => Math.Min(PieceSize, file.Size - (long)i * PieceSize);
        Interlocked.Add(ref _done, Enumerable.Range(0, count).Where(i => have[i] == 1).Sum(Length));
        using (var disk = File.OpenHandle(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, FileOptions.Asynchronous))
        using (var note = File.OpenHandle(path + ".have", FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read))
        {
            RandomAccess.Write(note, have, 0);
            RandomAccess.SetLength(note, count);
            await Parallel.ForEachAsync(Enumerable.Range(0, count).Where(i => have[i] != 1), new ParallelOptions { MaxDegreeOfParallelism = Lines, CancellationToken = stop }, async (i, any) =>
            {
                for (int attempt = 1; ; attempt++)
                {
                    long got = 0;
                    try
                    {
                        await PieceAsync(http, file, disk, (long)i * PieceSize, Length(i), n => { got += n; Interlocked.Add(ref _done, n); }, any);
                        RandomAccess.Write(note, [1], i);
                        return;
                    }
                    catch (Exception ex) when (!any.IsCancellationRequested && attempt < 6 && ex is HttpRequestException or IOException or OperationCanceledException)
                    {
                        any.ThrowIfCancellationRequested();
                        Interlocked.Add(ref _done, -got);
                        await Task.Delay(TimeSpan.FromSeconds(attempt * 2), any);
                    }
                }
            });
        }
        await using FileStream whole = File.OpenRead(path);
        if (Convert.ToHexStringLower(await SHA256.HashDataAsync(whole, stop)) == file.Hash) return;
        whole.Close();
        File.Delete(path);
        File.Delete(path + ".have");
        throw new InvalidDataException("A file arrived damaged and was deleted. Try again.");
    }

    private static async Task PieceAsync(HttpClient http, AiFile file, Microsoft.Win32.SafeHandles.SafeFileHandle disk, long from, long length, Action<int> came, CancellationToken stop)
    {
        using var silence = CancellationTokenSource.CreateLinkedTokenSource(stop);
        silence.CancelAfter(30_000);
        using var ask = new HttpRequestMessage(HttpMethod.Get, file.Url) { Headers = { Range = new RangeHeaderValue(from, from + length - 1) } };
        using HttpResponseMessage answer = await http.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, silence.Token);
        if (answer.StatusCode != HttpStatusCode.PartialContent) throw new HttpRequestException($"{(int)answer.StatusCode} from {new Uri(file.Url).Host}");
        await using Stream stream = await answer.Content.ReadAsStreamAsync(silence.Token);
        var block = new byte[128 << 10];
        for (long at = 0; at < length;)
        {
            silence.CancelAfter(30_000);
            int n = await stream.ReadAsync(block, silence.Token);
            if (n == 0) throw new IOException("ended early");
            n = (int)Math.Min(n, length - at);
            await RandomAccess.WriteAsync(disk, block.AsMemory(0, n), from + at, stop);
            at += n;
            came(n);
        }
    }

    /// <summary>Some archives hold a folder of their own; the files go where they are looked for. The proof comes last.</summary>
    private static void Unpack(string archive, string root, AiFile file)
    {
        string to = Path.Combine(root, file.To);
        Directory.CreateDirectory(to);
        using ZipArchive zip = ZipFile.OpenRead(archive);
        string proof = Path.GetFileName(file.Proof!);
        foreach (ZipArchiveEntry e in zip.Entries.Where(e => e.Name != "").OrderBy(e => e.Name == proof)) e.ExtractToFile(Path.Combine(to, e.Name), overwrite: true);
        if (!file.Present(root)) throw new InvalidDataException("A file is missing in the download.");
    }

    public void Dispose()
    {
        _disposed = true;
        lock (_gate) _stop?.Cancel();
        _work.Wait(2000);
    }
}
