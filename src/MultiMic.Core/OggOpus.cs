using System.Buffers.Binary;

namespace MultiMic.Core;

/// <summary>
/// WhatsApp and Telegram voice messages are Opus sound in an Ogg file. Windows can decode Opus but
/// not open Ogg, so the same packets are put into a WebM file, which it does open.
/// </summary>
public static class OggOpus
{
    public static bool Is(ReadOnlySpan<byte> file) => file.StartsWith("OggS"u8) && file[..Math.Min(file.Length, 200)].IndexOf("OpusHead"u8) >= 0;

    public static byte[] ToWebM(ReadOnlySpan<byte> ogg)
    {
        List<byte[]> packets = Packets(ogg);
        if (packets.Count < 3 || packets[0].Length < 19) throw new InvalidDataException("No sound in this file.");
        byte[] head = packets[0];

        byte[] audio = [.. Element(0xB5, Float(48000)), .. Element(0x9F, [head[9]])];
        byte[] track = [.. Element(0xD7, [1]), .. Element(0x73C5, [1]), .. Element(0x83, [2]), .. Element(0x86, "A_OPUS"u8), .. Element(0x63A2, head), .. Element(0xE1, audio)];
        var body = new List<byte>();
        body.AddRange(Element(0x1549A966, [.. Element(0x2AD7B1, [0x0F, 0x42, 0x40]), .. Element(0x4D80, "MicPilot"u8), .. Element(0x5741, "MicPilot"u8)]));
        body.AddRange(Element(0x1654AE6B, Element(0xAE, track)));

        var cluster = new List<byte>();
        double ms = 0;
        long start = 0;
        foreach (byte[] packet in packets.Skip(2)) // after the head and the tags
        {
            if (packet.Length == 0) continue;
            if (ms - start >= 1000) Close();
            if (cluster.Count == 0) { start = (long)ms; cluster.AddRange(Element(0xE7, Number(start))); }
            short offset = (short)(ms - start);
            cluster.AddRange(Element(0xA3, [0x81, (byte)(offset >> 8), (byte)offset, 0x80, .. packet]));
            ms += Duration(packet);
        }
        Close();

        byte[] header = [.. Element(0x4286, [1]), .. Element(0x42F7, [1]), .. Element(0x42F2, [4]), .. Element(0x42F3, [8]), .. Element(0x4282, "webm"u8), .. Element(0x4287, [4]), .. Element(0x4285, [2])];
        return [.. Element(0x1A45DFA3, header), .. Element(0x18538067, [.. body])];

        void Close()
        {
            if (cluster.Count > 0) body.AddRange(Element(0x1F43B675, [.. cluster]));
            cluster.Clear();
        }
    }

    /// <summary>The packets of the first stream; one can run over several pages.</summary>
    private static List<byte[]> Packets(ReadOnlySpan<byte> ogg)
    {
        var packets = new List<byte[]>();
        var open = new List<byte>();
        uint? stream = null;
        for (int at = 0; at + 27 <= ogg.Length && ogg[at..].StartsWith("OggS"u8);)
        {
            int segments = ogg[at + 26], data = at + 27 + segments;
            uint serial = BinaryPrimitives.ReadUInt32LittleEndian(ogg[(at + 14)..]);
            stream ??= serial;
            if (data > ogg.Length) break;
            for (int s = 0; s < segments; s++)
            {
                int size = ogg[at + 27 + s];
                if (data + size > ogg.Length) return packets; // cut off
                if (serial == stream)
                {
                    open.AddRange(ogg.Slice(data, size));
                    if (size < 255) { packets.Add([.. open]); open.Clear(); }
                }
                data += size;
            }
            at = data;
        }
        return packets;
    }

    /// <summary>Milliseconds in a packet, from its first bytes (RFC 6716, 3.1).</summary>
    public static double Duration(ReadOnlySpan<byte> packet)
    {
        int config = packet[0] >> 3;
        double frame = config < 12 ? new[] { 10.0, 20, 40, 60 }[config & 3] : config < 16 ? new[] { 10.0, 20 }[config & 1] : new[] { 2.5, 5, 10, 20 }[config & 3];
        int count = (packet[0] & 3) switch { 0 => 1, 3 => packet.Length > 1 ? packet[1] & 63 : 1, _ => 2 };
        return frame * count;
    }

    private static byte[] Element(uint id, ReadOnlySpan<byte> data)
    {
        byte[] name = Number(id), size = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(size, (ulong)(uint)data.Length | 1UL << 56);
        return [.. name, .. size, .. data];
    }

    private static byte[] Number(long value)
    {
        var all = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(all, value);
        int skip = 0;
        while (skip < 7 && all[skip] == 0) skip++;
        return all[skip..];
    }

    private static byte[] Float(float value)
    {
        var data = new byte[4];
        BinaryPrimitives.WriteSingleBigEndian(data, value);
        return data;
    }
}
