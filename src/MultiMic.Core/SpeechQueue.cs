namespace MultiMic.Core;

/// <summary>
/// Speech waiting to be played, in frames of 10 ms, at any speed without changing the
/// pitch: overlapping pieces are joined where the waves fit best.
/// </summary>
public sealed class SpeechQueue
{
    private const int Hop = AudioFormat.FrameSamples, Search = 240; // 5 ms either way
    private float[] _data = new float[48000];
    private readonly float[] _tail = new float[Hop];
    private int _length;
    private double _at;
    private bool _joining;

    public int Count => Math.Max(0, _length - (int)_at);

    public void Add(ReadOnlySpan<float> s)
    {
        int gone = Math.Max(0, (int)_at - Search);
        if (_length + s.Length > _data.Length)
        {
            float[] to = _length - gone + s.Length > _data.Length ? new float[(_length - gone + s.Length) * 2] : _data;
            Array.Copy(_data, gone, to, 0, _length - gone);
            (_data, _length, _at) = (to, _length - gone, _at - gone);
        }
        s.CopyTo(_data.AsSpan(_length));
        _length += s.Length;
    }

    /// <param name="speed">1 plays the sound unchanged.</param>
    public void Read(Span<float> frame, double speed)
    {
        frame.Clear();
        int at = (int)_at;
        bool changed = Math.Abs(speed - 1) > 0.01 && _length - at > Hop * 2 + Search;
        if (!changed && !_joining)
        {
            int n = Math.Min(frame.Length, _length - at);
            _data.AsSpan(at, n).CopyTo(frame);
            _at = at + n;
            return;
        }

        int start = _joining ? Fit(at) : at;
        for (int i = 0; i < Hop; i++)
        {
            float x = start + i < _length ? _data[start + i] : 0, t = (i + 0.5f) / Hop;
            frame[i] = _joining ? _tail[i] * (1 - t) + x * t : x;
        }
        _joining = changed;
        if (changed) for (int i = 0; i < Hop; i++) _tail[i] = _data[start + Hop + i];
        _at = Math.Min(_length, changed ? at + Hop * speed : start + Hop);
    }

    /// <summary>A whole recording at another speed.</summary>
    public static float[] Stretch(float[] sound, double speed)
    {
        var queue = new SpeechQueue();
        queue.Add(sound);
        var result = new List<float>((int)(sound.Length / speed) + Hop);
        var frame = new float[Hop];
        while (queue.Count > 0) { queue.Read(frame, speed); result.AddRange(frame); }
        return [.. result];
    }

    private int Fit(int at)
    {
        int best = at;
        double most = double.MinValue;
        for (int start = Math.Max(0, at - Search); start <= Math.Min(_length - Hop, at + Search); start += 4)
        {
            double xy = 0, yy = 1e-9;
            for (int i = 0; i < Hop; i += 4) { float y = _data[start + i]; xy += _tail[i] * y; yy += y * y; }
            double match = xy / Math.Sqrt(yy);
            if (match > most) { most = match; best = start; }
        }
        return best;
    }
}
