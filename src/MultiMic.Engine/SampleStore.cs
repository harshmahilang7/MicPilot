using System.Globalization;
using MultiMic.Core;
using NAudio.Wave;

namespace MultiMic.Engine;

/// <summary>
/// The clips of the user's own voice, all in one folder: ordinary WAV files the user
/// can hear and delete. The name begins with a label, so sorting by name groups them.
/// </summary>
public sealed class SampleStore
{
    private readonly Lock _gate = new();
    private volatile int _count;
    private volatile bool _full;
    private volatile int _megabytes, _limitMb;

    /// <param name="limitMb">0 for no limit.</param>
    public SampleStore(string folder, int limitMb = 300)
    {
        (Folder, _limitMb) = (folder, limitMb);
        try { Flatten(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write($"Voice samples: {ex.Message}"); }
        Recount();
    }

    public string Folder { get; }
    public int Count => _count;
    public bool Full => _full;
    public int Megabytes => _megabytes;
    public int LimitMb { get => _limitMb; set { _limitMb = value; Recount(); } }

    public void Recount()
    {
        long bytes = 0;
        int count = 0;
        if (Directory.Exists(Folder)) foreach (FileInfo f in new DirectoryInfo(Folder).EnumerateFiles("*.wav")) { count++; bytes += f.Length; }
        (_count, _megabytes) = (count, (int)(bytes >> 20));
        _full = _limitMb > 0 && bytes >= (long)_limitMb << 20;
    }

    public void Save(float[] clip)
    {
        lock (_gate)
        {
            try
            {
                if (!IsClear(clip)) return;
                if (SpeechStyle.Measure(clip) is not { } pitch) return;
                VoiceStyle style = SpeechStyle.Compare(pitch, Earlier());
                Recount();
                if (_full) return; // nothing of the user is deleted to make room
                Directory.CreateDirectory(Folder);
                string name = string.Create(CultureInfo.InvariantCulture, $"{Label(style)} {DateTime.Now:yyyy-MM-dd HH-mm-ss} pitch {pitch.PitchHz:F0} Hz moves {pitch.Movement:F1}.wav");
                using (var file = new WaveFileWriter(Path.Combine(Folder, name), new WaveFormat(AudioFormat.SampleRate, 16, 1)))
                    foreach (float s in clip) file.WriteSample(s);
                Recount();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write($"Cannot save a voice sample: {ex.Message}"); }
        }
    }

    /// <summary>Deletes clips that proved useless; see <see cref="Cleaner"/>.</summary>
    public void Clean(IReadOnlyDictionary<string, double> scores)
    {
        lock (_gate)
        {
            if (!Directory.Exists(Folder)) return;
            Clip[] clips = [.. new DirectoryInfo(Folder).EnumerateFiles("*.wav").Select(f => new Clip(f.Name, f.Length, scores.TryGetValue(f.Name, out double s) ? s : null))];
            string[] gone = Cleaner.Worthless(clips, (long)_limitMb << 20);
            foreach (string name in gone)
                try { File.Delete(Path.Combine(Folder, name)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write($"Voice sample {name}: {ex.Message}"); }
            Recount();
            if (gone.Length > 0) Log.Write($"Cleaner: {gone.Length} useless voice samples deleted, {_count} kept");
        }
    }

    /// <summary>The newest clips, 48 kHz.</summary>
    public IEnumerable<float[]> Newest(int count) => Named(count).Select(s => s.Sound);

    public IEnumerable<(string Name, float[] Sound)> Named(int count)
    {
        if (!Directory.Exists(Folder)) yield break;
        foreach (FileInfo file in new DirectoryInfo(Folder).EnumerateFiles("*.wav").OrderByDescending(f => f.LastWriteTime).Take(count))
        {
            float[]? sound = null;
            try
            {
                using var reader = new WaveFileReader(file.FullName);
                if (reader.WaveFormat is { SampleRate: AudioFormat.SampleRate, Channels: 1, BitsPerSample: 16 })
                {
                    var bytes = new byte[reader.Length];
                    reader.ReadExactly(bytes);
                    sound = [.. Enumerable.Range(0, bytes.Length / 2).Select(i => BitConverter.ToInt16(bytes, i * 2) / 32768f)];
                }
            }
            catch (Exception ex) when (ex is IOException or FormatException) { Log.Write($"Voice sample {file.Name}: {ex.Message}"); }
            if (sound is not null) yield return (file.Name, sound);
        }
    }

    private static string Label(VoiceStyle style) => style switch
    {
        VoiceStyle.HighPitch => "high-pitch", VoiceStyle.LowPitch => "low-pitch", VoiceStyle.Expressive => "expressive", _ => "normal",
    };

    /// <summary>Speech must stand well above the background: at least 20 dB.</summary>
    private static bool IsClear(float[] clip)
    {
        double[] power = [.. clip.Chunk(AudioFormat.FrameSamples).Select(f => f.Sum(x => (double)x * x)).Order()];
        return power.Length >= 100 && 10 * Math.Log10((power[power.Length * 9 / 10] + 1e-9) / (power[power.Length / 20] + 1e-9)) >= 20;
    }

    /// <summary>An earlier version used a folder for each label.</summary>
    private void Flatten()
    {
        foreach (string label in new[] { "high pitch", "low pitch", "expressive", "normal" })
        {
            string old = Path.Combine(Folder, label);
            if (!Directory.Exists(old)) continue;
            foreach (string file in Directory.EnumerateFiles(old, "*.wav").ToList())
                File.Move(file, Path.Combine(Folder, $"{label.Replace(' ', '-')} {Path.GetFileName(file)}"));
            if (!Directory.EnumerateFileSystemEntries(old).Any()) Directory.Delete(old);
        }
    }

    private List<PitchStats> Earlier()
    {
        var all = new List<PitchStats>();
        if (!Directory.Exists(Folder)) return all;
        foreach (string path in Directory.EnumerateFiles(Folder, "*.wav"))
        {
            string[] part = Path.GetFileNameWithoutExtension(path).Split(' ');
            int p = Array.IndexOf(part, "pitch"), m = Array.IndexOf(part, "moves");
            if (p >= 0 && m >= 0 && m + 1 < part.Length && double.TryParse(part[p + 1], CultureInfo.InvariantCulture, out double hz)
                && double.TryParse(part[m + 1], CultureInfo.InvariantCulture, out double moves) && hz > 0) all.Add(new PitchStats(hz, moves));
        }
        return all;
    }
}
