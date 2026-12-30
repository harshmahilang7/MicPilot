namespace MultiMic.Core;

public enum VoiceStyle { Normal, HighPitch, LowPitch, Expressive }

/// <param name="PitchHz">The middle of the pitch in a clip.</param>
/// <param name="Movement">How much the pitch moves, in semitones: flat reading is about 2, lively speech 4 or more.</param>
public readonly record struct PitchStats(double PitchHz, double Movement);

/// <summary>Measures the pitch of a clip and compares it with how the person usually speaks.</summary>
public static class SpeechStyle
{
    private const double HigherSemitones = 2, LowerSemitones = -1.5, MoreMovement = 1.4;
    /// <summary>With fewer earlier clips there is no "usual" yet.</summary>
    public const int LeastHistory = 5;

    /// <summary>Null when hardly any voiced sound was found.</summary>
    public static PitchStats? Measure(float[] clip)
    {
        const int rate = 8000, window = 320, step = 160; // 40 ms every 20 ms
        float[] s = Down(clip, AudioFormat.SampleRate / rate);
        double loud = s.Length < window ? 0 : Enumerable.Range(0, s.Length / window).Max(i => Energy(s, i * window, window));
        var tones = new List<double>();
        for (int at = 0; at + window + rate / 70 < s.Length; at += step)
        {
            if (Energy(s, at, window) < loud * 0.03) continue;
            if (Pitch(s, at, window, rate) is { } hz) tones.Add(12 * Math.Log2(hz));
        }
        if (tones.Count < 25) return null;
        tones.Sort();
        double At(double q) => tones[(int)(q * (tones.Count - 1))];
        return new PitchStats(Math.Pow(2, At(0.5) / 12), (At(0.85) - At(0.15)) / 2);
    }

    public static VoiceStyle Compare(PitchStats clip, IReadOnlyList<PitchStats> earlier)
    {
        if (earlier.Count < LeastHistory) return VoiceStyle.Normal;
        double Median(Func<PitchStats, double> of) => earlier.Select(of).Order().ElementAt(earlier.Count / 2);
        double higher = 12 * Math.Log2(clip.PitchHz / Median(e => e.PitchHz));
        return higher >= HigherSemitones ? VoiceStyle.HighPitch
            : higher <= LowerSemitones ? VoiceStyle.LowPitch
            : clip.Movement >= Median(e => e.Movement) * MoreMovement ? VoiceStyle.Expressive : VoiceStyle.Normal;
    }

    /// <summary>Autocorrelation, 70 to 420 Hz.</summary>
    private static double? Pitch(float[] s, int at, int window, int rate)
    {
        double best = 0, zero = Energy(s, at, window) + 1e-12;
        int lagBest = 0;
        for (int lag = rate / 420; lag <= rate / 70; lag++)
        {
            double xy = 0, yy = 1e-12;
            for (int i = 0; i < window; i++) { xy += s[at + i] * s[at + i + lag]; yy += s[at + i + lag] * s[at + i + lag]; }
            double match = xy / Math.Sqrt(zero * yy);
            if (match > best * 1.06) { best = match; lagBest = lag; } // a longer period must be clearly better, or it is an octave error
        }
        return best > 0.6 ? rate / (double)lagBest : null;
    }

    private static double Energy(float[] s, int at, int n) { double sum = 0; for (int i = at; i < at + n; i++) sum += s[i] * s[i]; return sum; }

    private static float[] Down(float[] s, int factor)
    {
        var r = new float[s.Length / factor];
        for (int i = 0; i < r.Length; i++) { float sum = 0; for (int k = 0; k < factor; k++) sum += s[i * factor + k]; r[i] = sum / factor; }
        return r;
    }
}
