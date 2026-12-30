namespace MultiMic.Core;

/// <summary>
/// Takes what the PC plays out of a microphone that hears the speakers. Knows the played sound, learns
/// the way from the speakers through the room to the mic, and subtracts it; what is left of it is
/// turned down where it, and not the user, makes the sound. With headphones there is nothing to
/// find, and the microphone passes unchanged.
/// <para>A partitioned filter in the frequency domain with the variable learning rate of J.-M. Valin
/// (2007), and a suppressor that compares microphone, played sound and remainder in every band.</para>
/// Called from one thread, with frames of 10 ms.
/// </summary>
public sealed class EchoCanceller
{
    private const int N = AudioFormat.FrameSamples, F = 1024, Bins = F / 2 + 1;
    private const int Parts = 40; // 400 ms: the delay of the speakers and the sound of the room
    private const float Tiny = 1e-10f;

    private readonly float[][] _xr = Make(Parts), _xi = Make(Parts), _wr = Make(Parts), _wi = Make(Parts);
    private readonly float[] _far = new float[F], _power = new float[Bins], _all = new float[Bins], _share = new float[Parts], _re = new float[F], _im = new float[F], _yr = new float[Bins], _yi = new float[Bins], _er = new float[Bins], _ei = new float[Bins];
    private readonly float[] _y = new float[N], _e = new float[N], _lastE = new float[N], _lastD = new float[N], _lastY = new float[N], _lastX = new float[N], _tail = new float[N], _window = new float[2 * N];
    private readonly float[] _sdd = new float[Bins], _see = new float[Bins], _sxx = new float[Bins], _syy = new float[Bins];
    private readonly float[] _deR = new float[Bins], _deI = new float[Bins], _dyR = new float[Bins], _dyI = new float[Bins], _gain = new float[Bins], _fE = new float[Bins], _fY = new float[Bins];
    private readonly float[] _dR = new float[Bins], _dI = new float[Bins], _sR = new float[Bins], _sI = new float[Bins], _uR = new float[Bins], _uI = new float[Bins];
    private int _head, _constrain, _quietFrames = int.MaxValue / 2;
    private float _pey = 1e-6f, _pyy = 1e-6f, _leak = 0.5f, _learned, _echo, _mix;
    private double _dSum, _eSum;

    // For a sound that suddenly comes earlier or later than learned: a hiccup of Windows, or a new call.
    private const int Reach = 2880, Piece = 4096, Long = 16384; // 60 ms either way
    private readonly float[] _dPast = new float[Piece + 2 * Reach], _yPast = new float[Piece + 2 * Reach], _loudness = new float[Bins], _smear = new float[Bins];
    private float[]? _ar, _ai, _br, _bi;
    private float _fitsAll;
    private int _known; // frames of echo alone from which its loudness was learned
    private float _fits = 1; // 1: the learned echo is in the microphone at the expected moment
    private float _likely;
    private int _deaf, _rest, _lost, _tried, _main, _lone;

    public EchoCanceller()
    {
        for (int i = 0; i < 2 * N; i++) _window[i] = MathF.Sin(MathF.PI * (i + 0.5f) / (2 * N));
        Array.Fill(_gain, 1f);
    }

    /// <summary>True while the played sound is really heard in the microphone.</summary>
    public bool Hears => _echo > 0.35f;
    /// <summary>
    /// Only the speakers are heard, the user is silent. What is left of them then is no voice, however
    /// much it may sound like one: a translation would make up sentences from it.
    /// </summary>
    public bool OnlySpeakers => _echo > 0.35f && _quietFrames < 25 && _near < 0.42f;
    private float _near = 1;
    private double _was, _is;
    private int _counted, _found;

    /// <summary>For the log: seconds of the speakers alone since the last call, how much of them was taken out, and how often they had to be found again.</summary>
    public (double Seconds, double Db, int Found) Report()
    {
        var r = (_counted / 100.0, 10 * Math.Log10((_was + 1e-12) / (_is + 1e-12)), _found);
        (_counted, _was, _is, _found) = (0, 0, 0, 0);
        return r;
    }
    /// <summary>For tests: how sure it is, 0 to 1.</summary>
    public float Echo => _echo;
    /// <summary>For tests: what it thinks and did.</summary>
    public string State => $"fits {_fits:F2} likely {_likely:F2} lost {_lost} known {_known} {_note}";
    private string _note = "";

    /// <summary>What was learned of the room, for the next start; null when there is too little. No sound can be made of it.</summary>
    public byte[]? Save()
    {
        if (_known < 300 || _echo < 0.35f) return null;
        using var to = new MemoryStream();
        using var w = new BinaryWriter(to);
        w.Write(Parts * 1000 + Bins);
        foreach (float[] a in (float[][])[.. _wr, .. _wi, _loudness]) foreach (float v in a) w.Write(v);
        return to.ToArray();
    }

    /// <summary>The played sound may come at another moment this time; that is found at once.</summary>
    public void Load(byte[] room)
    {
        if (room.Length != 4 + (2 * Parts + 1) * Bins * 4 || BitConverter.ToInt32(room) != Parts * 1000 + Bins) return;
        int at = 4;
        float[][] all = [.. _wr, .. _wi, _loudness];
        foreach (float[] a in all) for (int k = 0; k < Bins; k++, at += 4) a[k] = BitConverter.ToSingle(room, at);
        if (all.Any(a => a.Any(v => !float.IsFinite(v) || Math.Abs(v) > 1e6f))) { foreach (float[] a in all) Array.Clear(a); return; }
        (_known, _echo, _learned, _fits, _fitsAll, _leak) = (300, 0.6f, 1000, 1, 1, 0.1f);
    }

    /// <param name="mic">Changed in place; comes out 10 ms later while something plays.</param>
    /// <param name="played">What the PC played at that time or a little before.</param>
    public void Process(Span<float> mic, ReadOnlySpan<float> played)
    {
        float loud = 0;
        foreach (float s in played) loud += s * s;
        _quietFrames = loud / N > 1e-8f ? 0 : Math.Min(_quietFrames + 1, 1_000_000);
        bool active = _quietFrames < Parts + 20;
        if (!active && _mix <= 0) { Remember(mic); return; } // nothing plays: costs nothing

        // ---- the played sound, and what should arrive of it ----
        Array.Copy(_far, N, _far, 0, F - N);
        played.CopyTo(_far.AsSpan(F - N));
        _head = (_head + Parts - 1) % Parts;
        Array.Copy(_far, _re, F);
        Array.Clear(_im);
        Fft.Run(_re, _im, false);
        Array.Copy(_re, _xr[_head], Bins);
        Array.Copy(_im, _xi[_head], Bins);
        for (int k = 0; k < Bins; k++) _power[k] = 0.9f * _power[k] + 0.1f * (_re[k] * _re[k] + _im[k] * _im[k]);

        Array.Clear(_yr);
        Array.Clear(_yi);
        Array.Clear(_all);
        for (int p = 0; p < Parts; p++)
        {
            float[] xr = _xr[(_head + p) % Parts], xi = _xi[(_head + p) % Parts], wr = _wr[p], wi = _wi[p];
            for (int k = 0; k < Bins; k++) { _yr[k] += wr[k] * xr[k] - wi[k] * xi[k]; _yi[k] += wr[k] * xi[k] + wi[k] * xr[k]; _all[k] += xr[k] * xr[k] + xi[k] * xi[k]; }
        }
        Back(_yr, _yi);
        for (int i = 0; i < N; i++) _y[i] = _re[F - N + i];

        double dd = 0, ee = 0;
        for (int i = 0; i < N; i++) { _e[i] = mic[i] - _y[i]; dd += mic[i] * mic[i]; ee += _e[i] * _e[i]; }
        _dSum = 0.95 * _dSum + dd;
        _eSum = 0.95 * _eSum + ee;
        bool worse = _eSum > _dSum || ee > 2 * dd + 1e-7;
        if (_eSum > 1.6 * _dSum + 1e-6)
        {
            // It adds more than it takes away: the speakers were moved or the sound now goes elsewhere.
            for (int p = 0; p < Parts; p++) for (int k = 0; k < Bins; k++) { _wr[p][k] *= 0.5f; _wi[p][k] *= 0.5f; }
            _eSum = _dSum;
        }
        // Headphones: it goes on looking for an echo with full speed, or it would never notice the return to
        // the speakers; but what it guesses meanwhile is not subtracted.
        if (_echo < 0.2f && _known < 100) { if (_learned > 60 && ++_deaf > 100) (_learned, _deaf) = (0, 0); worse |= _echo < 0.12f; }
        else _deaf = 0;
        if (worse) mic.CopyTo(_e); // never worse than the plain microphone

        Array.Copy(_dPast, N, _dPast, 0, _dPast.Length - N);
        mic.CopyTo(_dPast.AsSpan(_dPast.Length - N));
        Array.Copy(_yPast, N, _yPast, 0, _yPast.Length - N);
        Array.Copy(_y, 0, _yPast, _yPast.Length - N, N);

        Learn(mic);
        Suppress(mic, active);
        if (OnlySpeakers && _quietFrames == 0)
        {
            _counted++;
            _was += dd;
            foreach (float v in mic) _is += v * v;
        }
        FindAgain();
    }

    /// <summary>
    /// When the echo is no longer where it was learned to be, looks for it nearby and moves all that
    /// was learned there, which takes no time; learning it again would take seconds.
    /// </summary>
    private void FindAgain()
    {
        if (_rest > 0) { _rest--; return; }
        _lost = _quietFrames == 0 && _echo > 0.3f && _fits < 0.3f && _likely > 0.45f && _known >= 100 ? _lost + 1 : Math.Max(0, _lost - 3);
        if (_lost < 5 || ++_tried % 4 != 0) return;
        float[] ar = _ar ??= new float[Long], ai = _ai ??= new float[Long], br = _br ??= new float[Long], bi = _bi ??= new float[Long];
        Array.Clear(ar); Array.Clear(ai); Array.Clear(br); Array.Clear(bi);
        // The newest piece of the microphone against a longer piece of the expected echo, and the other way round.
        int from = _dPast.Length - Piece;
        (int move, double fit) = Compare(_dPast, _yPast, from);
        (int back, double fitBack) = Compare(_yPast, _dPast, from);
        if (fitBack > fit) (move, fit) = (-back, fitBack);
        _note = $"found {move} ({fit:F2})";
        if (fit < 0.65 || Math.Abs(move) < 24) { if (_lost > 150) (_learned, _lost) = (0, 0); return; } // not found: learn anew, and quickly
        Shift(move);
        _found++;
        (_lost, _fits, _rest) = (0, 0.7f, 60);

        // How much later the piece of a is in b's past: at least 0, at most Reach.
        (int, double) Compare(float[] a, float[] b, int start)
        {
            Array.Clear(ar); Array.Clear(ai); Array.Clear(br); Array.Clear(bi);
            Array.Copy(a, start, ar, Reach, Piece);
            Array.Copy(b, start - Reach, br, 0, Piece + Reach);
            Fft.Run(ar, ai, false);
            Fft.Run(br, bi, false);
            for (int i = 0; i < Long; i++)
            {
                double f = Math.Min(i, Long - i) * (double)AudioFormat.SampleRate / Long;
                float re = ar[i] * br[i] + ai[i] * bi[i], im = ai[i] * br[i] - ar[i] * bi[i], size = MathF.Sqrt(re * re + im * im) + 1e-12f;
                float w = f is > 200 and < 6000 ? 1 / MathF.Sqrt(size) : 0; // half whitened: speech repeats itself at its pitch
                (ar[i], ai[i]) = (re * w, im * w);
            }
            Fft.Run(ar, ai, true);
            int best = 0;
            for (int i = 0; i <= Reach; i++) if (ar[i] > ar[best]) best = i;
            double xy = 0, xx = 0, yy = 0;
            for (int i = start; i < start + Piece; i++) { double x = a[i], y = b[i - best]; xy += x * y; xx += x * x; yy += y * y; }
            return (best, xy / (Math.Sqrt(xx * yy) + 1e-12));
        }
    }

    /// <summary>Everything learned comes this many samples later, or earlier.</summary>
    private void Shift(int samples)
    {
        var way = new float[Parts * N];
        for (int p = 0; p < Parts; p++) { Back(_wr[p], _wi[p]); Array.Copy(_re, 0, way, p * N, N); }
        for (int p = 0; p < Parts; p++)
        {
            Array.Clear(_re); Array.Clear(_im);
            for (int i = 0; i < N; i++) { int at = p * N + i - samples; if (at >= 0 && at < way.Length) _re[i] = way[at]; }
            Fft.Run(_re, _im, false);
            Array.Copy(_re, _wr[p], Bins);
            Array.Copy(_im, _wi[p], Bins);
        }
    }

    private void Learn(ReadOnlySpan<float> mic)
    {
        for (int i = 0; i < F - N; i++) _re[i] = 0;
        for (int i = 0; i < N; i++) _re[F - N + i] = mic[i] - _y[i];
        Array.Clear(_im);
        Fft.Run(_re, _im, false);
        Array.Copy(_re, _er, Bins);
        Array.Copy(_im, _ei, Bins);

        // How much of the remainder is still echo? From how both rise and fall together.
        float pey = 0, pyy = 0, see = 0, syy = 0, sxx = 0;
        for (int k = 2; k < Bins; k++)
        {
            float e2 = _er[k] * _er[k] + _ei[k] * _ei[k], y2 = _yr[k] * _yr[k] + _yi[k] * _yi[k];
            float de = e2 - _fE[k], dy = y2 - _fY[k];
            _fE[k] += 0.05f * de;
            _fY[k] += 0.05f * dy;
            pey += de * dy;
            pyy += dy * dy;
            see += e2; syy += y2; sxx += _power[k];
        }
        float speed = Math.Min(0.05f, 0.4f * syy / (see + Tiny));
        _pey = (1 - speed) * _pey + speed * pey;
        _pyy = Math.Max(Tiny, (1 - speed) * _pyy + speed * pyy);
        _leak = Math.Clamp(_pey / _pyy, 0.005f, 1);

        float usual = 0.35f * Math.Min(1, 0.3f * sxx / (see + Tiny)); // before anything is known
        bool ready = _learned > 60;
        float floor = 0; // relative to what is played, so that it learns as well from quiet sound
        for (int k = 2; k < 200; k++) floor += _all[k];
        floor = floor / 198 * 0.003f + 1e-7f;
        for (int k = 0; k < Bins; k++)
        {
            float e2 = _er[k] * _er[k] + _ei[k] * _ei[k] + Tiny, y2 = _yr[k] * _yr[k] + _yi[k] * _yi[k];
            float rate = ready ? Math.Min(0.5f, 0.7f * Math.Min(1, _leak * y2 / e2) + 0.3f * Math.Min(1, _leak * syy / (see + Tiny))) : usual;
            float g = 2 * rate / (_all[k] + _power[k] * 4 + floor);
            _er[k] *= g;
            _ei[k] *= g;
        }
        if (sxx > 1e-5f) _learned += ready ? 0 : Math.Min(1, usual * 4);
        // The parts that carry the sound learn faster than those that only carry noise.
        float most = 0, total = 0;
        for (int p = 0; p < Parts; p++) { float s = 0; for (int k = 0; k < 256; k++) s += _wr[p][k] * _wr[p][k] + _wi[p][k] * _wi[p][k]; _share[p] = MathF.Sqrt(s); if (_share[p] > most) (most, _main) = (_share[p], p); }
        for (int p = 0; p < Parts; p++) total += _share[p] += 0.1f * most + 1e-6f;
        for (int p = 0; p < Parts; p++)
        {
            float[] xr = _xr[(_head + p) % Parts], xi = _xi[(_head + p) % Parts], wr = _wr[p], wi = _wi[p];
            float share = Math.Min(8, _share[p] * Parts / total);
            for (int k = 0; k < Bins; k++) { wr[k] += share * (xr[k] * _er[k] + xi[k] * _ei[k]); wi[k] += share * (xr[k] * _ei[k] - xi[k] * _er[k]); }
        }
        // A part may only hold its own 10 ms. Two of them are cleaned each time.
        for (int n = 0; n < 2; n++)
        {
            int p = _constrain = (_constrain + 1) % Parts;
            Back(_wr[p], _wi[p]);
            Array.Clear(_re, N, F - N);
            Array.Clear(_im);
            Fft.Run(_re, _im, false);
            Array.Copy(_re, _wr[p], Bins);
            Array.Copy(_im, _wi[p], Bins);
        }
    }

    private void Suppress(Span<float> mic, bool active)
    {
        Spectrum(_lastD, mic, _dR, _dI);
        Spectrum(_lastY, _y, _uR, _uI);
        Spectrum(_lastE, _e, _sR, _sI);
        float same = 0, weight = 0, there = 0, should = 0, thereAll = 0, shouldAll = 0;
        // What was played about when this echo must have been, spread over some 50 ms.
        int when = (_head + Math.Max(0, _main - 3)) % Parts;
        for (int k = 0; k < Bins; k++) _smear[k] = Math.Max(_xr[when][k] * _xr[when][k] + _xi[when][k] * _xi[when][k], 0.82f * _smear[k]);
        for (int k = 0; k < Bins; k++)
        {
            const float s = 0.88f, t = 1 - s;
            float d2 = _dR[k] * _dR[k] + _dI[k] * _dI[k], e2 = _sR[k] * _sR[k] + _sI[k] * _sI[k], y2 = _uR[k] * _uR[k] + _uI[k] * _uI[k];
            _sdd[k] = s * _sdd[k] + t * d2;
            _see[k] = s * _see[k] + t * e2;
            _syy[k] = s * _syy[k] + t * y2;
            _deR[k] = s * _deR[k] + t * (_dR[k] * _sR[k] + _dI[k] * _sI[k]);
            _deI[k] = s * _deI[k] + t * (_dI[k] * _sR[k] - _dR[k] * _sI[k]);
            _dyR[k] = s * _dyR[k] + t * (_dR[k] * _uR[k] + _dI[k] * _uI[k]);
            _dyI[k] = s * _dyI[k] + t * (_dI[k] * _uR[k] - _dR[k] * _uI[k]);
            // 1: this band of the microphone is the played sound. 0: it is something else.
            float echo = Math.Min(1, (_dyR[k] * _dyR[k] + _dyI[k] * _dyI[k]) / (_sdd[k] * _syy[k] + 1e-18f));
            float kept = Math.Min(1, (_deR[k] * _deR[k] + _deI[k] * _deI[k]) / (_sdd[k] * _see[k] + 1e-18f));
            float left = Math.Clamp(_leak, 0.02f, 0.5f) * 1.6f * _syy[k]; // what the subtraction missed, on the safe side
            float g = Math.Min(MathF.Sqrt(Math.Max(0, 1 - left / (_see[k] + 1e-12f))), Math.Min(MathF.Sqrt(kept), 1 - echo * echo * echo));
            _sxx[k] = g;
            if (k is >= 6 and < 60) // low notes: a small drift of the clocks does not matter there
            {
                float n = 1 / (d2 + y2 + 1e-14f), x = (_dR[k] * _uR[k] + _dI[k] * _uI[k]) * n;
                (thereAll, shouldAll) = (thereAll + x, shouldAll + y2 * n);
                if (_known < 100 || d2 < 6 * _loudness[k] * _smear[k]) (there, should) = (there + x, should + y2 * n);
            }
            if (k is >= 6 and < 86) { float w = MathF.Sqrt(_syy[k]); same += echo * w; weight += w; } // 300 to 4000 Hz
        }
        float sure = weight > 1e-5f ? same / weight : 0;
        if (_quietFrames == 0) _echo += (sure - _echo) * (sure > _echo ? 0.08f : 0.004f);
        if (_quietFrames == 0 && should > 1.5f) _fits += // only from bands in which the user is not louder than the echo
            (Math.Clamp(there / should, 0, 1) - _fits) * 0.3f;

        // The second line: loudness alone. The room makes the played sound so and so loud in each band, however
        // late it comes; what is not clearly louder than that is held back while the times do not fit.
        float likely = 0, is_ = 0;
        for (int k = 6; k < 120; k++) { float d2 = _dR[k] * _dR[k] + _dI[k] * _dI[k]; likely += Math.Min(1, _loudness[k] * _smear[k] / (d2 + 1e-14f)); is_++; }
        likely /= is_;
        _likely += (likely - _likely) * 0.2f;
        if (_quietFrames == 0 && shouldAll > 1) _fitsAll += (Math.Clamp(thereAll / shouldAll, 0, 1) - _fitsAll) * 0.3f;
        bool alone = sure > 0.6f && _fitsAll > 0.6f;
        if (alone) _known = Math.Min(_known + 1, 10_000);
        // Loud sound, but far less of it than there should be: headphones were put on.
        _lone = _quietFrames == 0 && likely > 0.93f && !alone ? _lone + 1 : Math.Max(0, _lone - 2);
        for (int k = 0; k < Bins; k++)
        {
            float d2 = _dR[k] * _dR[k] + _dI[k] * _dI[k];
            if (alone && _smear[k] > 1e-7f) _loudness[k] += (d2 / (_smear[k] + 1e-9f) - _loudness[k]) * 0.04f;
            if (_lone > 60) _loudness[k] *= 0.9f;
        }
        if (_lone > 90 || _echo < 0.15f) _known = 0;
        float doubt = _known >= 100 && _lost > 1 && _quietFrames < 12 ? Math.Clamp((0.35f - _fits) * 6, 0, 1) : 0;
        if (doubt > 0)
            for (int k = 0; k < Bins; k++)
            {
                float d2 = _dR[k] * _dR[k] + _dI[k] * _dI[k], expect = 3 * (_loudness[Math.Max(0, k - 1)] + _loudness[k] + _loudness[Math.Min(Bins - 1, k + 1)]) / 3 * _smear[k];
                _sxx[k] = Math.Min(_sxx[k], 1 - doubt * Math.Min(1, expect / (d2 + 1e-14f)));
            }
        float strength = Math.Clamp((_echo - 0.2f) / 0.2f, 0, 1); // with headphones nothing is touched

        // Smooth over neighbouring bands, so that no whistling notes remain; down at once, up slowly.
        float middle = 0;
        for (int k = 6; k < 86; k++) middle += _sxx[k];
        middle /= 80;
        // Up quickly, so that no first word of the user is lost.
        _near += (middle - _near) * (middle > _near ? 0.3f : 0.12f);
        for (int k = 0; k < Bins; k++)
        {
            float g = (_sxx[Math.Max(0, k - 1)] + _sxx[k] + _sxx[Math.Min(Bins - 1, k + 1)]) / 3;
            g = MathF.Pow(g, Math.Clamp(3.2f - 4 * middle, 1, 3)) * Math.Clamp((middle - 0.1f) * 5, 0.2f, 1); // hard on echo alone, gentle once the user speaks
            g = 1 - strength * (1 - Math.Max(g, 0.003f));
            _gain[k] = g < _gain[k] ? 0.3f * _gain[k] + 0.7f * g : 0.5f * _gain[k] + 0.5f * g;
            _sR[k] *= _gain[k];
            _sI[k] *= _gain[k];
        }
        Back(_sR, _sI);
        float to = active ? 1 : 0;
        for (int i = 0; i < N; i++)
        {
            float clean = _tail[i] + _re[i] * _window[i];
            _tail[i] = _re[N + i] * _window[N + i];
            _mix = Math.Clamp(_mix + (to > _mix ? 1f : -1f) / N, 0, 1); // from the plain sound to this and back without a click
            mic[i] = mic[i] * (1 - _mix) + clean * _mix;
        }
    }

    /// <summary>So that the first frame after a silence has its predecessor.</summary>
    private void Remember(ReadOnlySpan<float> mic)
    {
        mic.CopyTo(_lastD);
        mic.CopyTo(_lastE);
        Array.Clear(_lastY);
        Array.Clear(_tail);
    }

    private void Spectrum(float[] last, ReadOnlySpan<float> now, float[] re, float[] im)
    {
        for (int i = 0; i < N; i++) { _re[i] = last[i] * _window[i]; _re[N + i] = now[i] * _window[N + i]; }
        Array.Clear(_re, 2 * N, F - 2 * N);
        Array.Clear(_im);
        now.CopyTo(last);
        Fft.Run(_re, _im, false);
        Array.Copy(_re, re, Bins);
        Array.Copy(_im, im, Bins);
    }

    /// <summary>Half a spectrum back to sound, in _re.</summary>
    private void Back(float[] re, float[] im)
    {
        for (int k = 0; k < Bins; k++) { _re[k] = re[k]; _im[k] = im[k]; }
        for (int k = 1; k < F / 2; k++) { _re[F - k] = re[k]; _im[F - k] = -im[k]; }
        _im[0] = _im[F / 2] = 0;
        Fft.Run(_re, _im, true);
    }

    private static float[][] Make(int n) => [.. Enumerable.Range(0, n).Select(_ => new float[Bins])];
}

/// <summary>A plain fast Fourier transform in place, for lengths that are powers of two.</summary>
public static class Fft
{
    private static readonly Dictionary<int, (float[] Cos, float[] Sin, int[] Swap)> Tables = [];

    public static void Run(float[] re, float[] im, bool back)
    {
        int n = re.Length;
        (float[] cos, float[] sin, int[] swap) = Table(n);
        for (int i = 0; i < n; i++) { int j = swap[i]; if (j > i) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); } }
        float sign = back ? 1 : -1;
        for (int half = 1, step = n / 2; half < n; half *= 2, step /= 2)
            for (int i = 0; i < n; i += 2 * half)
                for (int k = 0, t = 0; k < half; k++, t += step)
                {
                    int a = i + k, b = a + half;
                    float wr = cos[t], wi = sign * sin[t], r = re[b] * wr - im[b] * wi, m = re[b] * wi + im[b] * wr;
                    re[b] = re[a] - r; im[b] = im[a] - m;
                    re[a] += r; im[a] += m;
                }
        if (back) for (int i = 0; i < n; i++) { re[i] /= n; im[i] /= n; }
    }

    private static (float[], float[], int[]) Table(int n)
    {
        lock (Tables)
        {
            if (Tables.TryGetValue(n, out var known)) return known;
            int bits = int.TrailingZeroCount(n);
            var swap = new int[n];
            for (int i = 0; i < n; i++) for (int b = 0; b < bits; b++) if ((i >> b & 1) != 0) swap[i] |= 1 << (bits - 1 - b);
            return Tables[n] = ([.. Enumerable.Range(0, n / 2).Select(k => (float)Math.Cos(2 * Math.PI * k / n))], [.. Enumerable.Range(0, n / 2).Select(k => (float)Math.Sin(2 * Math.PI * k / n))], swap);
        }
    }
}
