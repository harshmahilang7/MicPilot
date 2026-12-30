using System.Buffers.Binary;
using System.Text;

namespace MultiMic.Core.VirtualMic;

/// <summary>
/// Describes a plain USB Audio Class 1.0 microphone: full speed, 48 kHz, 16 bit, mono, input
/// only. Windows drives it with its own built-in USB audio driver.
/// </summary>
public static class UsbMicDescriptors
{
    // pid.codes test ID, for development only. A release needs its own ID (free for open source).
    public const ushort VendorId = 0x1209, ProductId = 0x0001, Version = 0x0101;
    public const byte StreamInterface = 1, StreamEndpoint = 1;
    public const int BytesPerMs = AudioFormat.SampleRate / 1000 * 2;

    private static readonly string[] Strings = ["", "MicPilot", "MicPilot", "0003"];

    public static readonly byte[] Device =
    [
        18, 1, 0x10, 0x01, 0, 0, 0, 64,
        VendorId & 0xFF, VendorId >> 8, ProductId & 0xFF, ProductId >> 8, Version & 0xFF, Version >> 8,
        1, 2, 3, 1,
    ];

    public static readonly byte[] Configuration =
    [
        9, 2, 109, 0, 2, 1, 0, 0x80, 50,
        9, 4, 0, 0, 0, 1, 1, 0, 0,                          // audio control interface
        9, 0x24, 1, 0x00, 0x01, 39, 0, 1, 1,                // header, one streaming interface
        12, 0x24, 2, 1, 0x01, 0x02, 0, 1, 0, 0, 0, 0,       // input terminal 1: microphone, mono
        9, 0x24, 6, 3, 1, 1, 0x03, 0, 0,                    // feature unit 3: mute and volume
        9, 0x24, 3, 2, 0x01, 0x01, 0, 3, 0,                 // output terminal 2: to the PC
        9, 4, 1, 0, 0, 1, 2, 0, 0,                          // streaming interface, idle
        9, 4, 1, 1, 1, 1, 2, 0, 0,                          // streaming interface, active
        7, 0x24, 1, 2, 1, 0x01, 0x00,                       // linked to terminal 2, PCM
        11, 0x24, 2, 1, 1, 2, 16, 1, 0x80, 0xBB, 0x00,      // mono, 16 bit, 48000 Hz
        9, 5, 0x81, 0x05, BytesPerMs, 0, 1, 0, 0,           // isochronous input, every 1 ms
        7, 0x25, 1, 0, 0, 0, 0,
    ];

    /// <summary>What Windows can change on the microphone.</summary>
    public sealed class State
    {
        public byte Configuration, Alternate;
        public bool Muted;
        public short Volume; // 1/256 dB; 0 is unchanged
        public float Gain => Muted ? 0 : MathF.Pow(10, Volume / 256f / 20);
        public void Reset() { Configuration = Alternate = 0; Muted = false; Volume = 0; }
    }

    // Without a volume range of our own, Windows adds one up to +30 dB and boosts the voice.
    private const short MinVolume = -60 * 256, MaxVolume = 0, VolumeStep = 256;

    /// <summary>Answers a control request, or returns null to refuse it.</summary>
    public static byte[]? Control(ReadOnlySpan<byte> setup, ReadOnlySpan<byte> data, State state)
    {
        byte type = setup[0], request = setup[1];
        ushort value = BinaryPrimitives.ReadUInt16LittleEndian(setup[2..]);
        ushort index = BinaryPrimitives.ReadUInt16LittleEndian(setup[4..]);
        ushort length = BinaryPrimitives.ReadUInt16LittleEndian(setup[6..]);
        if (type is 0x21 or 0xA1) return index == 0x0300 ? Feature(type, request, value, data, state) : null;
        ref byte configuration = ref state.Configuration;
        ref byte alternate = ref state.Alternate;
        byte[]? reply = (type, request) switch
        {
            (0x80, 6) => Descriptor((byte)(value >> 8), (byte)value),
            (0x80, 0) or (0x81, 0) or (0x82, 0) => [0, 0],
            (0x80, 8) => [configuration],
            (0x81, 10) => [index == StreamInterface ? alternate : (byte)0],
            (0x00, 5) or (0x00, 1) or (0x00, 3) or (0x02, 1) => [],
            (0x00, 9) => [],
            (0x01, 11) when index <= 1 && value <= index => [],
            _ => null,
        };
        if ((type, request) == (0x00, 9)) { configuration = (byte)value; alternate = 0; }
        if (reply is not null && (type, request, index) == (0x01, 11, StreamInterface)) alternate = (byte)value;
        return reply is not null && reply.Length > length ? reply[..length] : reply;
    }

    private static byte[]? Feature(byte type, byte request, ushort value, ReadOnlySpan<byte> data, State state)
    {
        switch (type, request, value)
        {
            case (0xA1, 0x81, 0x0100): return [(byte)(state.Muted ? 1 : 0)];
            case (0x21, 0x01, 0x0100) when data.Length >= 1: state.Muted = data[0] != 0; return [];
            case (0xA1, 0x81, 0x0200): return Bytes(state.Volume);
            case (0xA1, 0x82, 0x0200): return Bytes(MinVolume);
            case (0xA1, 0x83, 0x0200): return Bytes(MaxVolume);
            case (0xA1, 0x84, 0x0200): return Bytes(VolumeStep);
            case (0x21, 0x01, 0x0200) when data.Length >= 2:
                state.Volume = Math.Clamp(BinaryPrimitives.ReadInt16LittleEndian(data), MinVolume, MaxVolume);
                return [];
            default: return null;
        }
        static byte[] Bytes(short v) => [(byte)v, (byte)(v >> 8)];
    }

    private static byte[]? Descriptor(byte type, byte index)
    {
        switch (type)
        {
            case 1: return Device;
            case 2 when index == 0: return Configuration;
            case 3 when index == 0: return [4, 3, 0x09, 0x04];
            case 3 when index < Strings.Length:
                byte[] text = Encoding.Unicode.GetBytes(Strings[index]);
                return [(byte)(text.Length + 2), 3, .. text];
            default: return null;
        }
    }
}
