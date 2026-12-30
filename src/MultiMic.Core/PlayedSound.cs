namespace MultiMic.Core;

/// <summary>
/// What the PC played during the last second, so that each microphone can look up what was played
/// when it heard something. Sound arrives in uneven pieces and every device has a clock of its own;
/// the times are therefore smoothed, and a microphone drifts into place sample by sample.
/// </summary>
public sealed class PlayedSound
{
    private const int Rate = AudioFormat.SampleRate, MostMargin = Rate / 16;
    private readonly float[] _ring = new float[Rate];
    private readonly Lock _gate = new();
    private long _written;
    /// <summary>For tests: how often silence had to be put in, and how often a microphone had to start anew.</summary>
    public int Gaps, Jumps, Empty;
    private double _time = double.NaN; // when the last written sample was played

    /// <param name="now">Seconds, from any steady clock.</param>
    public void Write(ReadOnlySpan<float> samples, double now)
    {
        lock (_gate)
        {
            double expected = double.IsNaN(_time) ? now : _time + samples.Length / (double)Rate, off = now - expected;
            if (Math.Abs(off) > 0.05)
            {
                // A gap, or a new start: silence in between.
                Gaps++;
                for (int i = 0; i < Math.Clamp(off * Rate, 0, Rate); i++) Put(0);
                expected = now;
                off = 0;
            }
            foreach (float s in samples) Put(s);
            _time = expected + off * 0.02;
        }
        void Put(float s) => _ring[(int)(_written++ % Rate)] = s;
    }

    /// <summary>One microphone's place in it.</summary>
    public sealed class Reader(PlayedSound from)
    {
        private long _at = -1;
        private double _off, _usual, _margin = 480; // how long to wait until a piece has surely arrived; found out by itself
        private int _frames;

        /// <summary>What was played around the time a frame of the microphone arrived; silence if nothing was.</summary>
        public void Read(Span<float> frame, double now)
        {
            lock (from._gate)
            {
                if (double.IsNaN(from._time)) { frame.Clear(); return; }
                double wanted = from._written + (now - from._time) * Rate - _margin - frame.Length, off = wanted - _at;
                if (_at < 0 || Math.Abs(off) > 4800) { _at = (long)wanted; _off = _usual = 0; _frames = 0; from.Jumps++; }
                else
                {
                    _off += (off - _off) * 0.01;
                    if (++_frames <= 400) _usual = _off; // the first moments say where it happens to be
                    // It need not be exact, only steady: the canceller has learned this very distance and
                    // would have to learn again with each step. So only a real drift of the clocks counts.
                    else if (_frames % 16 == 0 && Math.Abs(_off - _usual) > 200) { int step = Math.Sign(_off - _usual); _at += step; _off -= step; }
                }
                long missing = _at + frame.Length - from._written;
                if (missing > 0)
                {
                    from.Empty++;
                    // Windows hands it over later than thought. Once further back, it stays there.
                    double more = Math.Min(missing + 48, MostMargin - _margin);
                    if (more > 0) { _margin += more; _at -= (long)more; }
                }
                for (int i = 0; i < frame.Length; i++, _at++) frame[i] = _at >= 0 && _at < from._written && _at > from._written - Rate ? from._ring[(int)(_at % Rate)] : 0;
            }
        }
    }
}
