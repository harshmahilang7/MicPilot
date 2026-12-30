using System.Diagnostics;
using System.Net.Http.Json;
using MultiMic.Core;

namespace MultiMic.Engine;

/// <summary>
/// Hindi to English on this PC: Gemma listens and translates, Qwen3-TTS speaks in the registered
/// voice. Both run as own processes on the graphics card, so turning this off frees everything.
/// </summary>
public sealed partial class Translator : ITranslator
{
    // As a system message: next to unclear speech the model took it for what was said and spoke it.
    // The mark before the answer matters too: without it, half of the Hindi came back as Hindi.
    private const string Interpreter = "You are a speech interpreter. The user sends recordings in Hindi, English or a mix of both. Reply in one line. " +
        "If every word is English, write: EN. Otherwise write: HI: followed by what the speaker said in natural spoken English, keeping names and meaning. " +
        "If there are no understandable words, write: NONE";

    // Hearing and translating in one go loses the meaning of casual, halting Hindi. Written down
    // first and translated from the text, the same model gets it right far more often.
    private const string Hear = "You write down recordings of Hindi and English speech exactly as spoken, in Devanagari, with English words in Latin letters. Output only the text. If there are no understandable words, output only: NONE";
    // The voice model does not know Hindi. Given the words of the sample in Devanagari it repeats the
    // sample or babbles; the same sample with its words in Latin letters went from 2 to 14 right of 14.
    private const string HearLatin = "You write down recordings of Hindi and English speech exactly as spoken, only in Latin letters, the way Hindi is typed in chat. Every word, nothing else.";
    private const string FromText = "You translate casual spoken Hindi (mixed with English, transcribed by a machine, so some words may be misheard) into natural spoken English. " +
        "First work out what the speaker most likely meant, then reply with only the English. Keep every fact and question. Do not add anything. Where Hindi leaves open whether it is him or her, write them; never offer alternatives with a slash. A word used like a person, who does something, is called or is told something, is that person's name, also when it means a thing: keep it as a name, for example \"कैरम कहाँ है\" is \"Where is Kairam?\". You may get what the same speaker said just before. Use it only to understand who and what is meant; translate only the last text, and never repeat the earlier ones. Say the things that are named: \"उसको फाइल दे दी\" is \"I gave them the file\", not \"I gave it to them\". If the text already is entirely English, reply EN.";
    private const string FromTextConfident = "You translate casual, halting spoken Hindi and English (transcribed by a machine, so some words may be misheard) into English as a fluent, confident speaker would say it in a meeting. " +
        "First work out what the speaker most likely meant, then reply with only the English. Leave out filler words, repetitions and false starts. Keep every fact and question. Do not add anything. Where Hindi leaves open whether it is him or her, write them; never offer alternatives with a slash. A word used like a person, who does something, is called or is told something, is that person's name, also when it means a thing: keep it as a name, for example \"कैरम कहाँ है\" is \"Where is Kairam?\". You may get what the same speaker said just before. Use it only to understand who and what is meant; translate only the last text, and never repeat the earlier ones. Say the things that are named: \"उसको फाइल दे दी\" is \"I gave them the file\", not \"I gave it to them\".";

    private const string FluentHindi = "You turn casual, halting spoken Hindi (transcribed by a machine, so some words may be misheard) into what a fluent, confident speaker would say in a meeting: natural everyday Hindi, all in Devanagari. " +
        "Leave out filler words, repetitions and false starts. You may get what the same speaker said just before: use it only to understand, and repeat only the last text. Keep every fact, every question, who is meant and how polite it is. Do not translate and do not add anything. " +
        "If the text already is fluent, repeat it unchanged. If it clearly breaks off in the middle, begin your reply with ... Reply with only the Hindi.";

    private readonly bool _hindi;
    private readonly Context _context = new();
    private readonly string _voices = Path.Combine(Path.GetTempPath(), "MultiMic-voice-" + Guid.NewGuid().ToString("N"));
    private readonly Gemma _gemma;
    private readonly Func<IEnumerable<float[]>>? _more;
    private readonly string? _remember;
    private string _voiceName = "me";
    private int _seed = 1;
    private ModelProcess? _speaker;
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<string, float[]> _prepared = [];
    private volatile bool _busy;
    private long _usedAt;
    private volatile bool _ready, _failed;

    /// <param name="folder">Holds llama, crisp and models.</param>
    /// <param name="voice">The registered voice, 48 kHz.</param>
    /// <param name="more">Other recordings of the same voice, tried when the registered one does not work well.</param>
    /// <param name="remember">File for the sample that worked, so that the next start is quick.</param>
    /// <param name="hindi">Speaks fluent Hindi instead of English.</param>
    public Translator(string folder, float[] voice, Func<IEnumerable<float[]>>? more = null, string? remember = null, bool hindi = false)
    {
        _hindi = hindi;
        _remember = remember;
        _more = more;
        _gemma = Gemma.Acquire(folder);
        _ = Task.Run(() => StartAsync(folder, voice));
    }

    /// <summary>What understands speech; enough for notes. The setup offers each voice apart.</summary>
    public static bool Installed(string folder) => Has(folder, @"llama\llama-server.exe", @"models\gemma-e4b.gguf", @"models\gemma-mm.gguf");

    public static bool EnglishInstalled(string folder) => Installed(folder) && Has(folder, @"crisp\crispasr.exe", @"models\tts-tok.gguf")
        && (Has(folder, @"models\tts-1.7b.gguf") || Has(folder, @"models\tts-0.6b.gguf"));

    private static bool Has(string folder, params string[] files) => files.All(f => File.Exists(Path.Combine(folder, f)));

    /// <summary>The Hindi voice is quick enough only with the NVIDIA programs.</summary>
    public static bool HindiInstalled(string folder) => Installed(folder)
        && Has(folder, @"crisp\crispasr.exe", @"crisp\ggml-cuda.dll", @"models\chatterbox-v3-t3-q8_0.gguf", @"models\chatterbox-v3-s3gen-q8_0.gguf");

    public bool Ready => _ready;
    public bool Failed => _failed || _gemma.Failed || _speaker?.Failed == true;
    /// <summary>Hesitant speech comes out fluent, English too. English is then also spoken by the AI voice.</summary>
    public Func<bool>? BeConfident { get; init; }
    /// <summary>What was understood last, for tests.</summary>
    public string LastText { get; private set; } = "";
    /// <summary>Names the user often says; without them fast speech turns names into other words.</summary>
    public Func<string>? Names { get; init; }
    /// <summary>Earlier mistakes in understanding this user.</summary>
    public Learned? Learned { get; init; }
    /// <summary>Learned while the user talks.</summary>
    public NameList? KnownNames { get; init; }
    public Action? NamesChanged { get; init; }
    public (string Heard, string English) Last { get; private set; }
    public Action<string>? Timings { get; init; }

    private async Task StartAsync(string folder, float[] voice)
    {
        try
        {
            string model(string name) => Path.Combine(folder, "models", name);
            Directory.CreateDirectory(_voices);
            // Without guidance and with few steps it takes half the time, and every word was still understood.
            _speaker = _hindi
                ? new ModelProcess(Path.Combine(folder, "crisp", "crispasr.exe"), "--server", "--backend", "chatterbox", "-m", model("chatterbox-v3-t3-q8_0.gguf"),
                    "--codec-model", model("chatterbox-v3-s3gen-q8_0.gguf"), "--tts-cfg-scale", "0", "--tts-steps", "6", "--voice-dir", _voices, "--port", "{port}", "--api-keys", "{key}")
                : new ModelProcess(Path.Combine(folder, "crisp", "crispasr.exe"), "--server", "--backend", "qwen3-tts", "-m", File.Exists(model("tts-1.7b.gguf")) ? model("tts-1.7b.gguf") : model("tts-0.6b.gguf"),
                "--codec-model", model("tts-tok.gguf"), "--voice-dir", _voices, "--port", "{port}", "--api-keys", "{key}");
            if (_stop.IsCancellationRequested) { _speaker.Dispose(); return; }
            await Task.WhenAll(_gemma.ReadyAsync, _speaker.HealthyAsync());

            await ChooseVoiceAsync(voice);
            // The graphics card prepares itself anew for each length of sound, which can take seconds.
            // Better now than in the middle of a conversation.
            foreach (double seconds in new[] { 1, 2, 3, 4.5, 6, 8, 10, 12, 14 })
            {
                var sample = new float[(int)(seconds * AudioFormat.SampleRate)];
                for (int i = 0; i < sample.Length; i++) sample[i] = voice[i % voice.Length];
                await _gemma.AskAsync(sample, "", _stop.Token, role: Interpreter);
                string said = await _gemma.AskAsync(sample, "", _stop.Token, 200, Hear);
                await _gemma.AskAsync(null, said.Length > 0 ? said : "हाँ", _stop.Token, 200, FromText);
                await _gemma.AskAsync(null, said.Length > 0 ? said : "हाँ", _stop.Token, 200, _hindi ? FluentHindi : FromTextConfident);
            }
            foreach (string s in _hindi ? ["हाँ, ठीक है।", "मैं थोड़ी देर में बताता हूँ।", "ये काम कल तक हो जाएगा, आप चिंता मत कीजिए, मैं आपको शाम तक पूरी जानकारी भेज दूँगा।"] : new[] { "Hello.", "Hello, this is a short test.", "This is a longer test, so that the first real sentence can be spoken without any waiting at all, whatever its length may be." })
                await SpeakAsync(s, _ => { }, _stop.Token);
            _ready = !_stop.IsCancellationRequested;
            Log.Write("Translation ready");
            _ = LearnNamesAsync();
            if (_hindi) return; // short answers are the user's own voice then
            // The everyday answers are spoken in advance, so that "haan" becomes "Yes" at once.
            foreach (string answer in ShortReplies.Answers)
            {
                if (_stop.IsCancellationRequested) return;
                while (_busy) await Task.Delay(200, _stop.Token);
                var sound = new List<float>();
                string heard = "";
                for (int attempt = 0; attempt < 8; attempt++)
                {
                    sound.Clear();
                    _seed = attempt + 1;
                    await SpeakAsync(answer, sound.AddRange, _stop.Token);
                    heard = await HeardAsync([.. sound]);
                    if (SameWords.Score(answer, heard) < 0.99) continue; // only what was really understood
                    lock (_prepared) _prepared[answer] = [.. sound];
                    break;
                }
                _seed = 1;
                if (!_prepared.ContainsKey(answer)) Log.Write($"Translation: \"{answer}\" was not spoken clearly, heard \"{heard}\"");
            }
            Log.Write($"Translation: {_prepared.Count} of {ShortReplies.Answers.Count} short answers prepared");
            await ImproveAsync(voice);
        }
        catch (Exception ex)
        {
            if (_stop.IsCancellationRequested) return;
            if (_ready) { Log.Write($"Translation: short answers not prepared: {ex.Message}"); return; }
            _failed = true;
            Log.Write($"Translation cannot start: {ex.Message}");
        }
    }

    public async Task<bool> IsEnglishAsync(float[] start, CancellationToken stop) =>
        !_hindi && BeConfident?.Invoke() != true && (await _gemma.AskAsync(start, "", stop, role: Interpreter)).Trim().Equals("EN", StringComparison.OrdinalIgnoreCase);

    public async Task<bool> TranslateAsync(float[] sentence, Action<float[]> play, Action unfinished, CancellationToken stop)
    {
        _busy = true;
        _usedAt = Environment.TickCount64;
        try { return await TranslateNowAsync(sentence, play, unfinished, stop); }
        finally { _busy = false; _usedAt = Environment.TickCount64; }
    }

    private async Task<bool> TranslateNowAsync(float[] sentence, Action<float[]> play, Action unfinished, CancellationToken stop)
    {
        var time = Stopwatch.StartNew();
        bool confident = _hindi || BeConfident?.Invoke() == true;
        // Words spoken fast run together: "Rahul ne" was heard as "raw". Slowed down they are understood.
        if (sentence.Length < AudioFormat.SampleRate * 8) sentence = SpeechQueue.Stretch(sentence, 0.75);
        string known = string.Join(", ", new[] { Names?.Invoke() ?? "" }.Concat(KnownNames?.Top(25) ?? []).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));
        string names = known.Length > 0 ? $" The speaker often says these names: {known}. Use one only where the text has a word that sounds like it." : "";
        Last = default;
        if (sentence.Length < AudioFormat.SampleRate * 3 / 2) sentence = [.. sentence, .. new float[AudioFormat.SampleRate * 3 / 2 - sentence.Length]]; // single words are understood better with room around them
        string heard = (await _gemma.AskAsync(sentence, "", stop, 200, Hear)).ReplaceLineEndings(" ").Trim();
        long hearing = time.ElapsedMilliseconds;
        if (confident && Hesitation.Unfinished(heard)) unfinished();
        if (confident && Hesitation.OnlySounds(heard)) { LastText = "(um)"; return true; } // a fluent speaker does not say it
        string heardAs = heard;
        if (Learned is { } learned)
        {
            string corrected = learned.Correct(heard);
            if (corrected == heard && learned.Like(heard) is { Length: > 0 } alike)
                names += " This speaker was misheard before: " + string.Join("; ", alike.Select(c => $"\"{c.Heard}\" was really \"{c.Meant}\"")) + ". Correct the text only where the same mishearing is likely.";
            heard = corrected;
        }
        bool nothing = !heard.Any(char.IsLetter) || heard.Trim('.', ' ').Equals("NONE", StringComparison.OrdinalIgnoreCase);
        string text = nothing ? "" : _hindi ? await FluentAsync(heard, names, unfinished, stop) : ShortReplies.Translate(heard) ?? await _gemma.AskAsync(null, _context.With(heard, Environment.TickCount64), stop, 200, (confident ? FromTextConfident : FromText) + names);
        Last = (heardAs, nothing ? "" : text.Trim('.', ' ').Equals("EN", StringComparison.OrdinalIgnoreCase) ? "(your own voice)" : text);
        if (!nothing && KnownNames is not null) lock (_lately) if (_lately.Count < 40) _lately.Add(heard);
        string answer = $"{heard} | {text}";
        if (text.Trim('.', ' ').Equals("EN", StringComparison.OrdinalIgnoreCase)) text = "";
        long understood = time.ElapsedMilliseconds, first = 0;
        int samples = 0;
        LastText = text;
        // English, not understood, or still in Hindi script: the real voice is better than a guess.
        if (!text.Any(char.IsLetter) || !_hindi && text.Any(c => c is >= '\u0900' and <= '\u097F')) { LastText = $"(original voice: {answer})"; return false; }
        if (char.IsLetterOrDigit(text[^1])) text += _hindi ? "।" : "."; // the voice sounds unfinished without it
        float[]? prepared;
        lock (_prepared) _prepared.TryGetValue(text, out prepared);
        if (prepared is not null)
        {
            play(prepared);
            Log.Write($"Translation: short answer known after {time.ElapsedMilliseconds} ms");
            return true;
        }
        await SpeakAsync(text, s => { if (first == 0) first = time.ElapsedMilliseconds; samples += s.Length; play(s); }, stop);
        Log.Write($"Translation: understood in {hearing} ms, translated in {understood - hearing} ms, first sound after {first} ms, {samples / 48000.0:F1} s of speech");
        Timings?.Invoke($"heard in {hearing} ms: {heard}\n        translated in {understood} ms, first sound {first} ms, {samples / 48000.0:F1} s of speech ready after {time.ElapsedMilliseconds} ms: {text}");
        return true;
    }

    /// <summary>Empty when the user's own voice is just as good: a short answer, English, or already fluent.</summary>
    private async Task<string> FluentAsync(string heard, string names, Action unfinished, CancellationToken stop)
    {
        if (ShortReplies.Translate(heard) is not null || !heard.Any(c => c is >= '\u0900' and <= '\u097F')) return "";
        string fluent = (await _gemma.AskAsync(null, _context.With(heard, Environment.TickCount64), stop, 200, FluentHindi + names)).ReplaceLineEndings(" ").Trim();
        if (fluent.StartsWith("...", StringComparison.Ordinal) || fluent.StartsWith('…') || fluent.EndsWith("...", StringComparison.Ordinal) || fluent.EndsWith('…')) unfinished();
        fluent = fluent.Trim('.', '…', ' ');
        return MultiMic.Core.Learned.Plain(fluent) == MultiMic.Core.Learned.Plain(heard) ? "" : fluent;
    }

    public Task<string> TranscribeAsync(float[] sound) => _gemma.AskAsync(sound, "Transcribe this speech exactly. Reply with the text only.", CancellationToken.None);

    private Task<string> HeardAsync(float[] sound) =>
        _gemma.AskAsync(sound, "", _stop.Token, 100, _hindi ? "You write down Hindi recordings exactly as spoken, in Devanagari, every word. Output only the text. If there are no understandable words, output only: NONE"
            : "You write down English recordings exactly as spoken, every word. Output only the text. If there are no understandable words, output only: NONE");

    /// <summary>
    /// The voice model copies a voice from a sample, and with some samples it repeats words of the
    /// sample or babbles before saying what it should. So it is tried out: each sample has to say
    /// some sentences, which are listened to, and the first that gets every word right is used.
    /// </summary>
    private async Task ChooseVoiceAsync(float[] registered)
    {
        // Single words are the hardest, and in a meeting the most important.
        string[] tests = _hindi ? ["मैं घर जा रहा हूँ।", "क्या आपको मेरी आवाज़ आ रही है?", "ये काम कल तक हो जाएगा, आप चिंता मत कीजिए।"] : ["Yes.", "No.", "Hello.", "Okay.", "Can you hear me?", "I will send you the file tomorrow."];
        double best = -1;
        int number = 0;
        float[]? known = _remember is null ? null : VoiceStore.Load(_remember), chosen = null;
        IEnumerable<float[]> all = Samples(registered).Take(3).Concat((_more?.Invoke() ?? []).SelectMany(v => Samples(v).Take(2)));
        foreach (float[] sample in (known is null ? all : all.Prepend(known)).Take(10))
        {
            string name = $"me{number++}", words = (await _gemma.AskAsync(sample, "", _stop.Token, 200, HearLatin)).ReplaceLineEndings(" ").Trim();
            if (words.Any(c => c > 0x24F && char.IsLetter(c)) || !words.Any(char.IsLetter) || words == "NONE") continue;
            File.WriteAllBytes(Path.Combine(_voices, name + ".wav"), ModelProcess.Wav(ModelProcess.Down(Clean(sample), 2), 24000));
            File.WriteAllText(Path.Combine(_voices, name + ".txt"), words);
            string before = _voiceName;
            _voiceName = name;
            double score = 0, lost = 0;
            foreach (string test in tests)
            {
                var sound = new List<float>();
                await SpeakAsync(test, sound.AddRange, _stop.Token);
                double right = Match(test, await HeardAsync([.. sound]));
                score += right / tests.Length;
                if ((lost += 1 - right) >= 2) break; // hopeless, on to the next
            }
            if (score > best) (best, chosen) = (score, sample); else _voiceName = before;
            if (best >= (_hindi ? 0.9 : 0.99)) break;
        }
        Log.Write($"Translation: voice sample {_voiceName} chosen after {number}, {best:P0} of the words right");
        if (best >= (_hindi ? 0.9 : 0.99) && _remember is not null && !ReferenceEquals(chosen, known)) VoiceStore.Save(_remember, chosen!);
        if (best < 0.5) throw new InvalidOperationException("no recording of the voice works; register it again");
    }

    /// <summary>Hindi can be spelled in several right ways, so there letters are compared, not words.</summary>
    private double Match(string wanted, string heard) =>
        _hindi ? MultiMic.Core.Learned.Alike(MultiMic.Core.Learned.Plain(wanted), MultiMic.Core.Learned.Plain(heard)) : SameWords.Score(wanted, heard);

    /// <summary>Without its background noise, which the copied voice would otherwise carry into every word.</summary>
    private static float[] Clean(float[] sample, NoiseLevel level = NoiseLevel.High)
    {
        const int n = AudioFormat.FrameSamples;
        using RnNoise? noise = RnNoise.TryCreate();
        var stage = new NoiseStage(noise is null ? null : () => noise) { Level = level };
        float[] result = [.. sample, .. new float[(n - sample.Length % n) % n]];
        for (int at = 0; at < result.Length; at += n) stage.Process(result.AsSpan(at, n));
        return result;
    }

    /// <summary>Pieces of a recording, from pause to pause where there are any, equally loud.</summary>
    private static IEnumerable<float[]> Samples(float[] voice)
    {
        const int n = AudioFormat.FrameSamples, pause = 12;
        double[] power = [.. voice.Chunk(n).Where(c => c.Length == n).Select(c => c.Sum(x => (double)x * x))];
        if (power.Length < 200) yield break;
        double quiet = power.Max() * 0.004;
        var cuts = new List<int> { 0 };
        for (int i = 0, run = 0; i < power.Length; i++)
        {
            run = power[i] < quiet ? run + 1 : 0;
            if (run == pause) cuts.Add(i - pause / 2);
        }
        cuts.Add(power.Length);
        // Between real pauses first, longest first; the ends of the recording may cut a word.
        var pieces = from a in cuts from b in cuts where b - a is >= 200 and <= 900
                     orderby (a == 0 ? 1 : 0) + (b == power.Length ? 1 : 0), b - a descending
                     select (a, b);
        foreach (var (a, b) in pieces.Take(5))
        {
            float[] piece = voice[(a * n)..(b * n)];
            float peak = piece.Max(Math.Abs) + 1e-6f;
            yield return [.. piece.Select(x => x * 0.5f / peak), .. new float[AudioFormat.SampleRate / 2]];
        }
    }

    private async Task SpeakAsync(string text, Action<float[]> play, CancellationToken stop, string? voice = null)
    {
        var body = new
        {
            input = text, voice = voice ?? _voiceName, language = _hindi ? "hi" : "en", stream = true, response_format = "pcm", seed = _seed,
            consent_attestation = "The user registered this voice in MicPilot as their own.",
            spoken_disclaimer = false,
            marking_attestation = "The user accepted in MicPilot to tell listeners that the voice is AI-generated.",
        };
        using HttpResponseMessage r = await _speaker!.PostAsync("/v1/audio/speech", JsonContent.Create(body), stop);
        await using Stream stream = await r.Content.ReadAsStreamAsync(stop);
        var bytes = new byte[9600];
        int have = 0;
        // Slow speech takes about 0.1 s per letter. Much longer than that is babble, not the sentence.
        int allowed = (int)((1.2 + text.Length * 0.11) * AudioFormat.SampleRate), played = 0;
        var doubler = new Doubler();
        for (int read; (read = await stream.ReadAsync(bytes.AsMemory(have), stop)) > 0;)
        {
            have += read;
            int samples = have / 2;
            var received = new float[samples];
            for (int i = 0; i < samples; i++) received[i] = BitConverter.ToInt16(bytes, i * 2) / 32768f;
            float[] sound = doubler.Process(received);
            if (samples > 0) play(sound);
            if ((played += sound.Length) > allowed) { Log.Write($"Translation: speech cut off at {played / 48000.0:F1} s, it did not end by itself"); return; }
            if (have % 2 == 1) bytes[0] = bytes[have - 1];
            have %= 2;
        }
    }

    public void Dispose()
    {
        _ready = false;
        _stop.Cancel();
        _speaker?.Dispose();
        Gemma.Release();
        _ = Task.Run(async () => { await Task.Delay(1000); try { Directory.Delete(_voices, true); } catch (Exception) { /* temp folder */ } });
    }
}
