using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using MultiMic.Core;

namespace MultiMic.Engine;

/// <summary>
/// Writes down what is said, with the time, as spoken and in English. Speech is collected in
/// memory and written in batches, so the model is loaded only for some seconds every few minutes.
/// Meetings also take in what the PC plays, and end with a summary. What is not written yet waits
/// on disk, encrypted, so nothing is lost when the app closes and it takes no memory.
/// </summary>
public sealed class NoteTaker : IDisposable
{
    private const double BatchSpeechSeconds = 180;
    // Without the languages named, short pieces came back in English or even Russian. Measured on Hindi with
    // known text: 30 % of the letters wrong before, 19 % with this, 11 % with a person's sentences joined.
    private const string Listen = "You write down recordings of Hindi and English speech exactly as spoken, in Devanagari, with English words in Latin letters. Output only the text. If there are no understandable words, output only: NONE";
    private const double JoinSeconds = 25, JoinGap = 3;
    private const string OthersName = "Others";

    /// <param name="Meeting">File name of the meeting it belongs to, if any.</param>
    private sealed record Piece(DateTime At, string Who, double Seconds, string? Meeting)
    {
        /// <summary>Null once it is on disk.</summary>
        public float[]? Sound { get; set; }
        public string? Path { get; set; }
    }

    private readonly Func<string> _models;
    private readonly string _folder, _waiting;
    private readonly ConcurrentQueue<string> _ended = [];
    private readonly Lock _gate = new(), _disk = new();
    private readonly List<Piece> _pieces = [];
    private readonly SpeechCutter _mine = new();
    private readonly AutoResetEvent _wake = new(false);
    private volatile bool _daily, _meeting, _stop, _busy;
    private volatile string? _meetingName, _finished;
    private Others? _others;
    private readonly Dictionary<string, People> _people = []; // by meeting; only while it is being written

    /// <param name="waiting">Where speech is kept until it is written down.</param>
    public NoteTaker(string folder, string waiting, Func<string> models)
    {
        (_folder, _waiting, _models) = (folder, waiting, models);
        try { Restore(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write($"Notes: {ex.Message}"); }
        new Thread(Work) { IsBackground = true, Name = "Notes" }.Start();
    }

    public string Folder => _folder;
    public bool Listening => _daily || _meeting;
    public bool Meeting => _meeting;
    public bool Busy => _busy;
    /// <summary>The meeting notes completed last.</summary>
    public string? Finished => _finished;

    public bool Daily { get => _daily; set { _daily = value; if (!value) Flush(); } }

    public void StartMeeting()
    {
        if (_meeting) return;
        _finished = null;
        string name = $"Meeting {DateTime.Now:yyyy-MM-dd HH-mm}.md";
        try
        {
            Directory.CreateDirectory(_waiting);
            File.WriteAllText(Marker(name), ""); // if the app is closed now, the meeting is completed next time
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write($"Notes: {ex.Message}"); }
        _meetingName = name;
        _others = new Others((sound, at) => { Add(OthersName, sound, at); });
        _meeting = true;
    }

    public void EndMeeting()
    {
        if (!_meeting) return;
        Flush();
        _others?.Dispose();
        _others = null;
        _meeting = false;
        if (_meetingName is { } name) _ended.Enqueue(name);
        _meetingName = null;
        _wake.Set();
    }

    /// <summary>What the mic hears, after voice isolation and noise cancellation. Called by the audio thread.</summary>
    public void Hear(ReadOnlySpan<float> frame, bool voice)
    {
        if (!Listening) return;
        lock (_mine) if (_mine.Feed(frame.ToArray(), voice) is { } sound) Add("Me", sound, null);
    }

    public void Add(string who, float[] sound, DateTime? at)
    {
        double seconds = sound.Length / (double)AudioFormat.SampleRate;
        var piece = new Piece(at ?? DateTime.Now.AddSeconds(-seconds), who, seconds, _meetingName) { Sound = sound };
        lock (_gate) _pieces.Add(piece);
        _wake.Set();
    }

    private void Flush()
    {
        lock (_mine) if (_mine.Finish() is { } sound) Add("Me", sound, null);
        _wake.Set();
    }

    private string Marker(string meeting) => Path.Combine(_waiting, meeting + ".open");

    /// <summary>What an earlier run had not written down.</summary>
    private void Restore()
    {
        if (!Directory.Exists(_waiting)) return;
        foreach (string path in Directory.EnumerateFiles(_waiting, "*.speech"))
        {
            string[] part = Path.GetFileNameWithoutExtension(path).Split('~');
            if (part.Length == 4 && DateTime.TryParseExact(part[0], "yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime at))
                _pieces.Add(new Piece(at, part[1], new FileInfo(path).Length / 2.0 / AudioFormat.SampleRate, part[2] == "" ? null : part[2]) { Path = path });
        }
        foreach (string path in Directory.EnumerateFiles(_waiting, "*.open")) _ended.Enqueue(Path.GetFileNameWithoutExtension(path));
        if (_pieces.Count > 0) Log.Write($"Notes: {_pieces.Count} pieces of speech from before are still to be written");
    }

    private void SaveWaiting()
    {
        Piece[] unsaved;
        lock (_gate) unsaved = [.. _pieces.Where(p => p.Path is null)];
        foreach (Piece p in unsaved)
            try
            {
                string path = Path.Combine(_waiting, string.Create(CultureInfo.InvariantCulture, $"{p.At:yyyyMMdd-HHmmss-fff}~{p.Who}~{p.Meeting}~{Guid.NewGuid():N}.speech"));
                VoiceStore.Save(path, p.Sound!);
                (p.Path, p.Sound) = (path, null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { Log.Write($"Notes: {ex.Message}"); }
    }

    private void Work()
    {
        while (!_stop)
        {
            _wake.WaitOne(20_000);
            if (_stop) return;
            lock (_disk) SaveWaiting();
            Piece[] batch;
            lock (_gate)
            {
                bool old = _pieces.Count > 0 && DateTime.Now - _pieces.Min(p => p.At) > TimeSpan.FromMinutes(_meeting ? 5 : 10);
                if (_ended.IsEmpty && !old && _pieces.Sum(p => p.Seconds) < BatchSpeechSeconds && (Listening || _pieces.Count == 0)) continue;
                batch = [.. _pieces.OrderBy(p => p.At)];
            }
            _busy = true;
            try { WriteAsync(batch).GetAwaiter().GetResult(); }
            catch (Exception ex)
            {
                Log.Write($"Notes: {ex.Message}"); // tried again with the next batch
                Thread.Sleep(5000);
            }
            finally { _busy = false; }
        }
    }

    private async Task WriteAsync(Piece[] batch)
    {
        if (batch.Length == 0 && _ended.All(name => !File.Exists(Path.Combine(_folder, name)))) { while (_ended.TryPeek(out string? empty)) Complete(empty); return; }
        Gemma gemma = Gemma.Acquire(_models());
        try
        {
            await gemma.ReadyAsync;
            var lines = new List<(Piece Piece, string Text)>();
            foreach (var (first, sound) in Join(batch))
                if (await NoteAsync(gemma, sound) is { } text) lines.Add((first, text));

            Directory.CreateDirectory(_folder);
            foreach (var day in lines.Where(l => l.Piece.Meeting is null).GroupBy(l => l.Piece.At.Date))
                Append(Path.Combine(_folder, $"{day.Key:yyyy-MM-dd}.md"), $"# Notes {day.Key:d MMMM yyyy}\n", day.Select(l => $"**{l.Piece.At:HH:mm}** {l.Text}"));
            foreach (var meeting in lines.Where(l => l.Piece.Meeting is not null).GroupBy(l => l.Piece.Meeting!))
                Append(Path.Combine(_folder, meeting.Key), $"# {Path.GetFileNameWithoutExtension(meeting.Key)}\n", meeting.Select(l => $"**{l.Piece.At:HH:mm} {l.Piece.Who}:** {l.Text}"));
            lock (_gate) _pieces.RemoveAll(batch.Contains);
            foreach (Piece p in batch) if (p.Path is { } path) File.Delete(path);

            while (_ended.TryPeek(out string? name))
            {
                lock (_gate) if (_pieces.Any(p => p.Meeting == name)) return; // its last words come with the next batch
                string file = Path.Combine(_folder, name);
                if (File.Exists(file))
                {
                    string all = await File.ReadAllTextAsync(file);
                    string summary = await SummariseAsync(gemma, all);
                    int body = all.IndexOf('\n') + 1;
                    await File.WriteAllTextAsync(file, $"{all[..body]}\n{summary}\n\n## Everything that was said\n{all[body..]}");
                    _finished = file;
                }
                Complete(name);
            }
        }
        finally { Gemma.Release(); }
    }

    private void Complete(string meeting)
    {
        _people.Remove(meeting);
        _ended.TryDequeue(out _);
        File.Delete(Marker(meeting));
        File.Delete(PeopleFile(meeting)); // voices of others are not kept
    }

    private string PeopleFile(string meeting) => Path.Combine(_waiting, meeting + ".people");

    /// <summary>So that everyone keeps the same number when the app is restarted during a meeting. Encrypted, and gone with the end of the meeting.</summary>
    private float[][] Known(string meeting)
    {
        if (!File.Exists(PeopleFile(meeting)) || VoiceStore.Load(PeopleFile(meeting)) is not { Length: > 1 } all) return [];
        int size = (int)Math.Round(all[0] * 10000);
        return size > 0 && all.Length % size == 1 ? [.. all[1..].Chunk(size)] : [];
    }

    /// <summary>What one person says without a break belongs together: the more is heard at once, the better it is understood.</summary>
    private IEnumerable<(Piece First, float[] Sound)> Join(Piece[] batch)
    {
        Piece[] named = NameOthers(batch);
        for (int i = 0; i < named.Length;)
        {
            Piece first = named[i];
            var sound = new List<float>();
            DateTime end = first.At;
            for (; i < named.Length && (sound.Count == 0 || named[i].Who == first.Who && named[i].Meeting == first.Meeting
                && (named[i].At - end).TotalSeconds < JoinGap && sound.Count / (double)AudioFormat.SampleRate + named[i].Seconds < JoinSeconds); i++)
            {
                if ((named[i].Sound ?? VoiceStore.Load(named[i].Path!)) is { } more) sound.AddRange(more);
                end = named[i].At.AddSeconds(named[i].Seconds);
            }
            if (sound.Count > 0) yield return (first, [.. sound]);
        }
    }

    /// <summary>Person 1, Person 2 and so on instead of "Others", by their voices.</summary>
    private Piece[] NameOthers(Piece[] batch)
    {
        Piece[] result = [.. batch];
        foreach (var meeting in Enumerable.Range(0, batch.Length).Where(i => batch[i].Who == OthersName && batch[i].Meeting is not null).GroupBy(i => batch[i].Meeting!))
            try
            {
                int[] at = [.. meeting];
                float[]?[] like = VoiceProcess.Describe(at.Select(i => batch[i].Sound ?? VoiceStore.Load(batch[i].Path!)));
                if (!_people.TryGetValue(meeting.Key, out People? people)) _people[meeting.Key] = people = new People(Known(meeting.Key));
                int[] who = people.Tell([.. at.Select((i, n) => (batch[i].Seconds, like[n]))]);
                Directory.CreateDirectory(_waiting);
                if (people.Count > 0) VoiceStore.Save(PeopleFile(meeting.Key), [people.Voices[0].Length / 10000f, .. people.Voices.SelectMany(v => v)]);
                for (int n = 0; n < at.Length; n++) if (who[n] > 0) result[at[n]] = batch[at[n]] with { Who = $"Person {who[n]}" };
            }
            catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException) { Log.Write($"Notes: cannot tell the people apart: {ex.Message}"); }
        return result;
    }

    /// <summary>One line when it was English already, else the original with the English below.</summary>
    private static async Task<string?> NoteAsync(Gemma gemma, float[] sound)
    {
        // Two questions: asked for both at once, the model often leaves out Hindi altogether.
        async Task<string> AskAsync(string more) => (await gemma.AskAsync(sound, more, CancellationToken.None, 700, Listen)).ReplaceLineEndings(" ").Trim();
        string text = await AskAsync("");
        if (text.Any(Foreign) && (text = await AskAsync("The language is Hindi.")).Any(Foreign)) return null;
        if (!text.Any(char.IsLetter) || text.Trim('.', ' ').Equals("NONE", StringComparison.OrdinalIgnoreCase)) return null;
        if (!text.Any(Hindi))
        {
            // Now and then Hindi comes in Latin letters.
            string written = await gemma.AskAsync(null, "Someone said the text below. If it is Hindi written in Latin letters, reply with the same words in Devanagari and nothing else. If it is English, reply SAME.\n\n" + text, CancellationToken.None, 700);
            if (written.Any(Hindi) && !written.Any(Foreign)) text = written.ReplaceLineEndings(" ").Trim();
        }
        string english = await gemma.AskAsync(null, "Translate into natural English. Reply with the translation only. If the text is already English, reply SAME.\n\n" + text, CancellationToken.None, 700);
        if (english.Trim('.', ' ').Equals("SAME", StringComparison.OrdinalIgnoreCase)) return text;
        return $"{text}  \n*{english.ReplaceLineEndings(" ").Trim()}*";
    }

    private static bool Hindi(char c) => c is >= '\u0900' and <= '\u097f';
    private static bool Foreign(char c) => char.IsLetter(c) && c > '\u024f' && !Hindi(c);

    private static void Append(string path, string title, IEnumerable<string> lines)
    {
        string text = string.Join("\n\n", lines);
        if (text.Length == 0) return;
        if (!File.Exists(path)) File.WriteAllText(path, title, new UTF8Encoding(true));
        File.AppendAllText(path, $"\n{text}\n");
    }

    private static async Task<string> SummariseAsync(Gemma gemma, string notes)
    {
        const int part = 12_000;
        if (notes.Length > part)
        {
            var parts = new StringBuilder();
            for (int at = 0; at < notes.Length; at += part)
                parts.AppendLine(await gemma.AskAsync(null, "List the main points, decisions and tasks in this part of a meeting, briefly:\n\n" + notes[at..Math.Min(notes.Length, at + part)], CancellationToken.None, 500));
            notes = parts.ToString();
        }
        return await gemma.AskAsync(null, "Below are notes of a meeting. Use only what is in them and do not guess. Write in markdown: \"## Summary\" with 2 to 5 short points in English, \"## सार\" with the same points in simple Hindi, " +
            "and \"## Tasks\" with who does what, or \"None\".\n\n" + notes, CancellationToken.None, 900);
    }

    public void Dispose()
    {
        _stop = true;
        _others?.Dispose();
        Flush();
        lock (_disk) SaveWaiting();
    }

    /// <summary>The other people: everything the PC plays, cut into pieces of speech.</summary>
    private sealed class Others : IDisposable
    {
        private readonly OthersCapture _capture;
        private readonly WebRtcVoiceDetector _detector = new();
        private readonly MicAnalyzer _analyzer;
        private readonly SpeechCutter _cutter = new();
        private readonly Action<float[], DateTime?> _done;
        private float[] _frame = new float[AudioFormat.FrameSamples];
        private int _filled;

        public Others(Action<float[], DateTime?> done)
        {
            _done = done;
            _analyzer = new MicAnalyzer(_detector);
            _capture = new OthersCapture(sound =>
            {
                foreach (float s in sound)
                {
                    _frame[_filled] = s;
                    if (++_filled < _frame.Length) continue;
                    _filled = 0;
                    float[] whole = _frame;
                    _frame = new float[AudioFormat.FrameSamples];
                    if (_cutter.Feed(whole, _analyzer.Process(whole).IsVoice) is { } piece) _done(piece, null);
                }
            });
        }

        public void Dispose()
        {
            _capture.Dispose();
            if (_cutter.Finish() is { } sound) _done(sound, null);
            _detector.Dispose();
        }
    }
}
