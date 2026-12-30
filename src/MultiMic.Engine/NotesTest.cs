using System.Text.Json;
using MultiMic.Core;

namespace MultiMic.Engine;

/// <summary>Compares ways of asking for the words of short pieces of Hindi with known text.</summary>
public static class NotesTest
{
    public static int Listen(string folder, string clips)
    {
        Gemma gemma = Gemma.Acquire(folder);
        gemma.ReadyAsync.Wait();
        const string old = "Transcribe this speech exactly, in the script of its language. Reply with the text only. If there is no clear speech, reply NONE.";
        const string role = "You write down recordings of Hindi and English speech exactly as spoken, in Devanagari, with English words in Latin letters. Output only the text. If there are no understandable words, output only: NONE";
        var sums = new Dictionary<string, (double Wrong, double All, int Foreign, int None)>();
        var time = System.Diagnostics.Stopwatch.StartNew();
        foreach (JsonElement e in JsonDocument.Parse(File.ReadAllText(Path.Combine(clips, "list.json"))).RootElement.EnumerateArray())
        {
            if (time.Elapsed.TotalSeconds > 75) break;
            string truth = Letters(e[1].GetString()!), file = Path.Combine(clips, e[0] + ".wav");
            if (!File.Exists(file)) continue;
            float[] sound = Read(file);
            // As in a conversation: pieces of about two seconds, cut where it is quietest.
            var pieces = new List<float[]>();
            for (int at = 0; at < sound.Length;)
            {
                int end = Math.Min(sound.Length, at + 96_000);
                if (sound.Length - end < 48_000) end = sound.Length;
                else end = Enumerable.Range(0, 100).Select(i => end - 24_000 + i * 480).MinBy(p => sound.Skip(p).Take(1440).Sum(Math.Abs));
                pieces.Add(sound[at..end]);
                at = end;
            }
            string Slow(float[] x, string prompt, string? system) => gemma.AskAsync(x.Length < 8 * AudioFormat.SampleRate ? SpeechQueue.Stretch(x, .75) : x, prompt, default, 300, system).Result.ReplaceLineEndings(" ");
            var ways = new Dictionary<string, Func<List<string>>>
            {
                ["old"] = () => [.. pieces.Select(p => gemma.AskAsync(p, old, default, 300).Result)],
                ["role"] = () => [.. pieces.Select(p => gemma.AskAsync(p, "", default, 300, role).Result)],
                ["role+slow"] = () => [.. pieces.Select(p => Slow(p, "", role))],
                ["role+slow+before"] = () => { var said = new List<string>(); foreach (float[] p in pieces) said.Add(Slow(p, "", said.Count == 0 ? role : role + "\n\nSaid just before, only to understand it better, never repeat it: " + string.Join(" ", said.TakeLast(3)))); return said; },
                ["joined"] = () => [Slow(sound, "", role)],
            };
            foreach (var (name, way) in ways)
            {
                List<string> said = way();
                string all = Letters(string.Concat(said));
                var s = sums.GetValueOrDefault(name);
                sums[name] = (s.Wrong + Distance(truth, all), s.All + truth.Length, s.Foreign + said.Count(x => !x.Any(c => c is >= '\u0900' and <= '\u097f')), s.None + said.Count(x => x.Contains("NONE")));
                if (e[0].ToString() is "1" or "6") Log.Write($"{name}: {string.Join(" | ", said)}");
            }
        }
        foreach (var (name, s) in sums) Log.Write($"{name,-18} letters wrong {100 * s.Wrong / s.All:F1} %, pieces without Hindi {s.Foreign}, given up {s.None}");
        Gemma.Release();
        return 0;
    }

    /// <summary>A meeting of recordings, cut as in a conversation; each clip is another person, all speak twice. Hears nothing of this PC.</summary>
    public static int Meeting(string folder, string output, string clips, string[] who)
    {
        using var notes = new NoteTaker(output, Path.Combine(output, "waiting"), () => folder);
        var hidden = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        typeof(NoteTaker).GetField("_meetingName", hidden)!.SetValue(notes, "Meeting test.md");
        typeof(NoteTaker).GetField("_meeting", hidden)!.SetValue(notes, true);
        DateTime at = DateTime.Now.AddMinutes(-3);
        for (int round = 0; round < 2; round++)
            foreach (string w in who)
            {
                float[] all = Read(Path.Combine(clips, w + ".wav"));
                all = round == 0 ? all[..(all.Length / 2)] : all[(all.Length / 2)..];
                foreach (float[] piece in all.Chunk(110_000).Where(c => c.Length > 30_000))
                {
                    notes.Add(w == who[0] ? "Me" : "Others", piece, at);
                    at = at.AddSeconds(piece.Length / 48000.0 + .6);
                }
                at = at.AddSeconds(1);
                Log.Write($"spoken by {w}");
            }
        notes.EndMeeting();
        var time = System.Diagnostics.Stopwatch.StartNew();
        while (notes.Finished is null && time.Elapsed.TotalSeconds < 60) Thread.Sleep(100);
        Log.Write($"written after {time.Elapsed.TotalSeconds:F1} s; left in waiting: {Directory.GetFiles(Path.Combine(output, "waiting")).Length}");
        return 0;
    }

    /// <summary>Fetches a part, stops, damages what is there, goes on, and fetches it whole.</summary>
    public static int Parts(string folder, string part)
    {
        using var ai = new AiDownloader(() => folder, () => { });
        AiPart Now() => ai.Parts.First(p => p.Name == part);
        void Wait(double seconds, string what)
        {
            var time = System.Diagnostics.Stopwatch.StartNew();
            int last = -1;
            while (time.Elapsed.TotalSeconds < seconds && Now().Percent is { } p) { if (p / 10 != last / 10) Log.Write($"{what}: {p} %"); last = p; Thread.Sleep(100); }
            Log.Write($"{what}: {time.Elapsed.TotalSeconds:F0} s, {Now()}");
        }
        Log.Write($"{Now()}");
        ai.Get(part); Wait(35, "first"); ai.Cancel(part); Thread.Sleep(1500);
        string[] half = Directory.GetFiles(folder, "*.part");
        foreach (string h in half)
        {
            byte[] have = File.ReadAllBytes(h + ".have");
            Log.Write($"stopped: {have.Count(b => b == 1)} of {have.Length} pieces kept");
            if (Array.IndexOf(have, (byte)1) is >= 0 and var i) using (FileStream f = File.OpenWrite(h)) { f.Position = i * (8L << 20) + 1000; f.Write(new byte[64]); }
        }
        ai.Get(part); Wait(300, "damaged"); if (Now().Problem is not null) { ai.Get(part); }
        Wait(420, "again");
        Log.Write($"left over: {Directory.GetFiles(folder).Length}, files: {string.Join(" ", Directory.GetDirectories(folder).Select(d => Path.GetFileName(d) + " " + Directory.GetFiles(d).Length))}");
        return 0;
    }

    /// <summary>Mutes the MicPilot microphone for a moment and lets it be opened again.</summary>
    public static int OwnMute()
    {
        using var mic = new OwnMic();
        Log.Write($"before: {mic.Muted}");
        using (var all = new NAudio.CoreAudioApi.MMDeviceEnumerator())
            foreach (var d in all.EnumerateAudioEndPoints(NAudio.CoreAudioApi.DataFlow.Capture, NAudio.CoreAudioApi.DeviceState.Active))
                using (d) if (d.FriendlyName.Contains("(MicPilot)")) d.AudioEndpointVolume.Mute = true;
        Log.Write($"muted by another program: {mic.Muted}");
        mic.Unmute("test");
        Log.Write($"after: {mic.Muted}");
        return mic.Muted == false ? 0 : 1;
    }

    private static string Letters(string s) => new([.. s.Normalize(System.Text.NormalizationForm.FormC).Where(c => char.IsLetterOrDigit(c) || c is >= '\u0900' and <= '\u0963').Where(c => c != '\u093c')]);

    private static float[] Read(string path)
    {
        byte[] b = File.ReadAllBytes(path);
        int i = 12, format = 1, rate = 16000;
        while (System.Text.Encoding.ASCII.GetString(b, i, 4) != "data") { if (b[i] == 'f' && b[i + 1] == 'm') (format, rate) = (BitConverter.ToInt16(b, i + 8), BitConverter.ToInt32(b, i + 12)); i += 8 + BitConverter.ToInt32(b, i + 4); }
        i += 8;
        float[] x = format == 3 ? [.. Enumerable.Range(0, (b.Length - i) / 4).Select(n => BitConverter.ToSingle(b, i + n * 4))] : [.. Enumerable.Range(0, (b.Length - i) / 2).Select(n => BitConverter.ToInt16(b, i + n * 2) / 32768f)];
        int up = AudioFormat.SampleRate / rate;
        return [.. Enumerable.Range(0, (x.Length - 1) * up).Select(n => x[n / up] + (x[n / up + 1] - x[n / up]) * (n % up) / up)];
    }

    private static int Distance(string a, string b)
    {
        int[] row = [.. Enumerable.Range(0, b.Length + 1)];
        for (int i = 1; i <= a.Length; i++)
        {
            int corner = row[0];
            row[0] = i;
            for (int j = 1; j <= b.Length; j++) (corner, row[j]) = (row[j], Math.Min(Math.Min(row[j], row[j - 1]) + 1, corner + (a[i - 1] == b[j - 1] ? 0 : 1)));
        }
        return row[^1];
    }
}
