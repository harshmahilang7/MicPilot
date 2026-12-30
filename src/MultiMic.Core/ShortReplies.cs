namespace MultiMic.Core;

/// <summary>
/// Everyday short answers, translated by a fixed list. In a meeting "haan" must always be "Yes";
/// a model that hears only half a second sometimes makes up something else.
/// </summary>
public static class ShortReplies
{
    private static readonly Dictionary<string, string> Known = Build(
        ("Yes.", "हाँ|हां|हा|जी|जी हाँ|जी हां|हाँ जी|हां जी|haan|han|haa|ha|ji|ji haan|haan ji"),
        ("Yes, yes.", "हाँ हाँ|हां हां|haan haan"),
        ("No.", "नहीं|नही|ना|जी नहीं|nahi|nahin|na|ji nahi"),
        ("No, no.", "नहीं नहीं|नही नही|nahi nahi"),
        ("Okay.", "ठीक है|ठीक|ओके|चलो ठीक है|हाँ ठीक है|हां ठीक है|theek hai|thik hai|theek|okay|ok|haan theek hai"),
        ("I see.", "अच्छा|अच्छा अच्छा|achha|accha|acha"),
        ("Right.", "सही|सही है|सही बात है|बिल्कुल सही|sahi|sahi hai|sahi baat hai"),
        ("Absolutely.", "बिल्कुल|बिलकुल|bilkul"),
        ("Hello.", "हेलो|हैलो|हलो|नमस्ते|नमस्कार|hello|namaste|namaskar"),
        ("Hello, hello.", "हेलो हेलो|हैलो हैलो|hello hello"),
        ("Thank you.", "धन्यवाद|शुक्रिया|थैंक यू|थैंक्स|dhanyavaad|dhanyavad|shukriya|thank you|thanks"),
        ("Sorry.", "सॉरी|माफ़ करना|माफ करना|माफ़ कीजिए|माफ कीजिए|sorry|maaf karna|maaf kijiye"),
        ("What?", "क्या|kya"), ("Why?", "क्यों|kyun|kyon"), ("When?", "कब|kab"), ("Where?", "कहाँ|कहां|kahan"), ("How?", "कैसे|kaise"), ("Who?", "कौन|kaun"),
        ("One second.", "एक सेकंड|एक मिनट|रुको|रुकिए|एक मिनट रुको|ek second|ek minute|ruko|rukiye"),
        ("Come on.", "चलो|चलिए|chalo|chaliye"),
        ("Bye.", "बाय|अलविदा|bye|alvida"));

    /// <summary>All the English answers, so that they can be spoken in advance.</summary>
    public static IReadOnlyCollection<string> Answers { get; } = [.. Known.Values.Distinct()];

    /// <summary>Null when it is not one of them.</summary>
    public static string? Translate(string heard)
    {
        string plain = Plain(heard);
        return Known.TryGetValue(plain, out string? english) ? english : null;
    }

    private static string Plain(string s) =>
        string.Join(' ', new string([.. s.ToLowerInvariant().Select(c => char.IsPunctuation(c) || c is '।' or '|' ? ' ' : c)]).Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static Dictionary<string, string> Build(params (string English, string Hindi)[] all)
    {
        var d = new Dictionary<string, string>();
        foreach (var (english, hindi) in all) foreach (string h in hindi.Split('|')) d[Plain(h)] = english;
        return d;
    }
}
