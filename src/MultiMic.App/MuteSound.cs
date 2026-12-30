using System.Media;

namespace MultiMic.App;

/// <summary>A quiet tick: lower when muted, higher when live again.</summary>
public static class MuteSound
{
    private static readonly SoundPlayer Muted = Tick(520), Live = Tick(1040);

    public static void Play(bool muted)
    {
        try { (muted ? Muted : Live).Play(); }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException) { /* no output device */ }
    }

    private static SoundPlayer Tick(double hz)
    {
        const int rate = 48000, samples = rate * 60 / 1000;
        var wav = new MemoryStream();
        var w = new BinaryWriter(wav);
        w.Write("RIFF"u8); w.Write(36 + samples * 2); w.Write("WAVEfmt "u8);
        w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(samples * 2);
        for (int i = 0; i < samples; i++)
        {
            double t = i / (double)rate, fade = Math.Min(1, t / 0.002) * Math.Exp(-t / 0.012);
            w.Write((short)(Math.Sin(2 * Math.PI * hz * t) * fade * 0.18 * short.MaxValue));
        }
        wav.Position = 0;
        var player = new SoundPlayer(wav);
        player.Load();
        return player;
    }
}
