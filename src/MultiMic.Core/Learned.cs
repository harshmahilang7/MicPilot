using System.Globalization;
using System.Text;

namespace MultiMic.Core;

public sealed record Correction(string Heard, string Meant);

/// <summary>What was misheard before and what the user had really said. Thread-safe.</summary>
public sealed class Learned
{
    private const int Most = 200, HintsAtOnce = 4;
    private const double Similar = 0.55;
    private readonly Lock _gate = new();
    private readonly List<Correction> _all = [];

    public Learned(IEnumerable<Correction>? known = null) { if (known is not null) _all.AddRange(known.Take(Most)); }

    public Correction[] All { get { lock (_gate) return [.. _all]; } }

    public void Add(string heard, string meant)
    {
        (heard, meant) = (heard.Trim(), meant.Trim());
        if (Plain(heard).Length == 0 || Plain(meant).Length == 0) return;
        lock (_gate)
        {
            _all.RemoveAll(c => Plain(c.Heard) == Plain(heard)); // the newest correction counts
            if (Plain(heard) == Plain(meant)) return;            // it was right after all
            if (_all.Count >= Most) _all.RemoveAt(0);
            _all.Add(new Correction(heard, meant));
        }
    }

    public void Clear() { lock (_gate) _all.Clear(); }

    /// <summary>The same words as in an earlier mistake mean the same again. Not for one or two words, which could be meant this time.</summary>
    public string Correct(string heard)
    {
        string plain = Plain(heard);
        if (plain.Count(c => c == ' ') < 2) return heard;
        lock (_gate) return _all.FirstOrDefault(c => Plain(c.Heard) == plain)?.Meant ?? heard;
    }

    /// <summary>Earlier mistakes that resemble this sentence, most alike first.</summary>
    public Correction[] Like(string heard)
    {
        string plain = Plain(heard);
        lock (_gate)
            return [.. _all.Select(c => (Correction: c, Match: Math.Max(Alike(Plain(c.Heard), plain), Alike(Plain(c.Meant), plain))))
                .Where(c => c.Match >= Similar).OrderByDescending(c => c.Match).Take(HintsAtOnce).Select(c => c.Correction)];
    }

    /// <summary>Without marks and spelling variants: "हाँ!" and "हां" are the same.</summary>
    public static string Plain(string text)
    {
        var result = new StringBuilder();
        foreach (char c in text.Normalize(NormalizationForm.FormD).ToLowerInvariant())
        {
            if (c is '\u093C') continue; // dot below: ज़ and ज
            if (c is '\u0901') { result.Append('\u0902'); continue; } // chandrabindu
            bool letter = char.IsLetterOrDigit(c) || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;
            if (letter) result.Append(c);
            else if (result.Length > 0 && result[^1] != ' ') result.Append(' ');
        }
        return result.ToString().Trim();
    }

    /// <summary>1 for the same letters in the same order, 0 for nothing in common.</summary>
    public static double Alike(string a, string b)
    {
        if (a == b) return 1;
        if (a.Length < 2 || b.Length < 2) return 0;
        var pairs = new Dictionary<(char, char), int>();
        for (int i = 1; i < a.Length; i++) pairs[(a[i - 1], a[i])] = pairs.GetValueOrDefault((a[i - 1], a[i])) + 1;
        int common = 0;
        for (int i = 1; i < b.Length; i++)
            if (pairs.TryGetValue((b[i - 1], b[i]), out int left) && left > 0) { common++; pairs[(b[i - 1], b[i])] = left - 1; }
        return 2.0 * common / (a.Length + b.Length - 2);
    }

    /// <summary>Everyday sentences to practise with, spoken as fast as in real life.</summary>
    public static readonly string[] Practice =
    [
        "मैं घर जा रहा हूँ।", "तुम क्या कर रहे हो?", "मैं थोड़ी देर में फ़ोन करता हूँ।", "आज मीटिंग कितने बजे है?", "मुझे अभी समय नहीं है।",
        "उसको बोलो कि मैं आ रहा हूँ।", "ये काम कल तक हो जाएगा।", "मैंने उसको पहले ही बता दिया था।", "क्या आपको मेरी आवाज़ आ रही है?", "एक मिनट रुको, मैं देखता हूँ।",
        "फ़ाइल मैंने भेज दी है, देख लो।", "अभी नहीं, थोड़ी देर बाद करते हैं।", "ये वाला सही नहीं है, दूसरा दिखाओ।", "मुझे समझ नहीं आया, फिर से बोलो।", "क्लाइंट को क्या जवाब देना है?",
        "कल मैं ऑफ़िस नहीं आऊँगा।", "इसका पैसा कितना लगेगा?", "चलो ठीक है, बाद में बात करते हैं।", "वो लोग अभी तक नहीं आए।", "मेरे को लगता है ये काम नहीं करेगा।",
    ];
}
