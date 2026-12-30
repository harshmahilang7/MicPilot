using System.Diagnostics;
using System.Globalization;
using MultiMic.Core;

namespace MultiMic.Engine;

public sealed partial class Translator
{
    private const int QuietMs = 20_000, AtOnce = 6;
    private const double LeastGain = 0.01;
#if TOOLS
    private volatile bool _improved;
#endif

    /// <summary>Clips of the voice collected while the user talks, by file name.</summary>
    public Func<IEnumerable<(string Name, float[] Sound)>>? NewSamples { get; init; }
    /// <summary>Gets how well each clip tried so far works, 0 for not at all.</summary>
    public Action<IReadOnlyDictionary<string, double>>? Judged { get; init; }

    /// <summary>
    /// While nobody speaks, tries clips that were collected since the last time. One that says every
    /// word right and sounds more like the user is used from the next start on; not at once, because
    /// a voice that changes in the middle of a conversation would be noticed.
    /// </summary>
    private async Task ImproveAsync(float[] registered)
    {
        if (_hindi || _remember is null || NewSamples is null) return;
        string listFile = _remember + ".tried", folder = Path.Combine(_voices, "compare");
        var tried = new Dictionary<string, double>();
        if (File.Exists(listFile))
            foreach (string[] part in File.ReadAllLines(listFile).Select(l => l.Split('|')))
                if (part.Length == 2 && double.TryParse(part[1], CultureInfo.InvariantCulture, out double score)) tried[part[0]] = score;
        (string Name, float[] Sound)[] fresh = [.. NewSamples().Where(s => !tried.ContainsKey(s.Name)).Take(AtOnce)];
        if (fresh.Length == 0) return;
        string[] sentences = ["I will send you the file tomorrow, after the meeting.", "Can you hear me clearly now?", "That is a very good idea, let us do it this week."];
        Directory.CreateDirectory(Path.Combine(folder, "mine"));
        Directory.CreateDirectory(Path.Combine(folder, "spoken"));
        int real = 0;
        foreach (float[] x in NewSamples().Take(8).Select(s => s.Sound).Prepend(registered)) Save($"mine/{real++}", x);

        double best = (await LikenessAsync(_voiceName)).Like;
        double before = best;
        for (int i = 0; i < fresh.Length; i++)
        {
            float[]? sample = Samples(fresh[i].Sound).FirstOrDefault();
            if (sample is null) { Judge(0); continue; }
            await QuietAsync();
            string words = (await _gemma.AskAsync(sample, "", _stop.Token, 200, HearLatin)).ReplaceLineEndings(" ").Trim(), name = $"new{i}";
            if (words.Any(c => c > 0x24F && char.IsLetter(c)) || !words.Any(char.IsLetter) || words == "NONE") { Judge(0); continue; }
            File.WriteAllBytes(Path.Combine(_voices, name + ".wav"), ModelProcess.Wav(ModelProcess.Down(Clean(sample), 2), 24000));
            File.WriteAllText(Path.Combine(_voices, name + ".txt"), words);
            var (right, like) = await LikenessAsync(name);
            // Only babble is worthless; a clip with a word wrong may do better another time.
            Judge(right < 0.6 ? 0 : right < 0.99 ? right / 2 : like);
            if (right < 0.99 || like < best + LeastGain || !await EveryWordAsync(name)) continue;
            best = like;
            VoiceStore.Save(_remember, sample);

            void Judge(double score)
            {
                tried[fresh[i].Name] = Math.Max(0, score);
                File.AppendAllLines(listFile, [string.Create(CultureInfo.InvariantCulture, $"{fresh[i].Name}|{Math.Max(0, score):F3}")]);
            }
        }
        Judged?.Invoke(tried);
        Log.Write(string.Create(CultureInfo.InvariantCulture, $"Translation: tried {fresh.Length} new voice samples; likeness {before:F2}, {(best > before ? $"{best:F2} from the next start on" : "none was better")}"));

#if TOOLS
        _improved = true;
#endif

        void Save(string name, float[] x)
        {
            var raw = new byte[x.Length * 4];
            Buffer.BlockCopy(x, 0, raw, 0, raw.Length);
            File.WriteAllBytes(Path.Combine(folder, name + ".f32"), raw);
        }

        async Task<bool> EveryWordAsync(string name)
        {
            foreach (string test in new[] { "Yes.", "No.", "Hello.", "Okay." })
            {
                var sound = new List<float>();
                await QuietAsync();
                await SpeakAsync(test, sound.AddRange, _stop.Token, name);
                if (SameWords.Score(test, await HeardAsync([.. sound])) < 0.99) return false;
            }
            return true;
        }

        async Task<(double Right, double Like)> LikenessAsync(string name)
        {
            double right = 0;
            var all = new List<float>();
            foreach (string s in sentences)
            {
                var sound = new List<float>();
                await QuietAsync();
                await SpeakAsync(s, sound.AddRange, _stop.Token, name);
                right += name == _voiceName ? 1 : SameWords.Score(s, await HeardAsync([.. sound]));
                all.AddRange(sound);
            }
            right /= sentences.Length;
            if (right < 0.99) return (right, 0);
            foreach (string old in Directory.GetFiles(Path.Combine(folder, "spoken"))) File.Delete(old);
            Save($"spoken/{name}", [.. all]);
            using var p = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "MultiMic.Voice.exe"), ["--like", Path.Combine(folder, "mine"), Path.Combine(folder, "spoken")])
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
            string last = (await p.StandardOutput.ReadToEndAsync(_stop.Token)).TrimEnd().Split('\n')[^1];
            return double.TryParse(last.Split(' ')[0], CultureInfo.InvariantCulture, out double like) ? (right, like) : (right, 0);
        }
    }

    private readonly List<string> _lately = []; // in memory only, and only until the names are picked out

    /// <summary>Picks the names out of what was said, while nobody speaks.</summary>
    private async Task LearnNamesAsync()
    {
        try
        {
            while (KnownNames is not null)
            {
                await Task.Delay(3000, _stop.Token);
                string[] lines;
                lock (_lately) lines = [.. _lately];
                if (lines.Length < 3) continue;
                await QuietAsync();
                string reply = await _gemma.AskAsync(null, string.Join('\n', lines), _stop.Token, 120,
                    "The user sends lines of transcribed Hindi and English speech. Find every proper name in them: people, companies, products, websites, places. Write them all in Latin letters with a capital first letter, separated by commas, for example: अर्जुन becomes Arjun. A word used like a person, who does something or is told something, is a name, even if it is also a thing. Leave out other ordinary words and words like bhai or sir. If there is no name at all, write: NONE");
                lock (_lately) _lately.RemoveRange(0, lines.Length);
                Timings?.Invoke($"names in {lines.Length} lines: {reply}");
                if (KnownNames.Add(reply)) NamesChanged?.Invoke();
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or ObjectDisposedException) { }
    }

    /// <summary>Waits for a time without conversation, so that nobody has to wait for a trial.</summary>
    private async Task QuietAsync()
    {
        while (_busy || Environment.TickCount64 - Interlocked.Read(ref _usedAt) < QuietMs) await Task.Delay(300, _stop.Token);
    }
}
