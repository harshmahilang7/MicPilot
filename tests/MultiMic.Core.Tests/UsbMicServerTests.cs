using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using MultiMic.Core;
using MultiMic.Core.VirtualMic;

namespace MultiMic.Core.Tests;

/// <summary>Plays the part of the Windows driver against the virtual microphone.</summary>
public sealed class UsbMicServerTests : IDisposable
{
    private readonly UsbMicServer _server = new();
    private readonly TcpClient _tcp = new();
    private readonly NetworkStream _net;
    private uint _sequence;

    public UsbMicServerTests()
    {
        _tcp.Connect("127.0.0.1", _server.Port);
        _net = _tcp.GetStream();
        _net.ReadTimeout = 3000;
    }

    public void Dispose() { _tcp.Dispose(); _server.Dispose(); }

    private byte[] Read(int n) { byte[] b = new byte[n]; _net.ReadExactly(b); return b; }
    private static int Int(byte[] b, int at) => BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(at));

    private void Import()
    {
        byte[] bus = new byte[32];
        Encoding.ASCII.GetBytes(UsbMicServer.BusId, bus);
        _net.Write([0x01, 0x11, 0x80, 0x03, 0, 0, 0, 0, .. bus]);
        Assert.Equal(0, Read(8)[7]);
        Assert.Equal(0x12, Read(312)[300]);
    }

    private uint Submit(bool input, uint endpoint, int length, int packets, byte[]? setup = null)
    {
        byte[] h = new byte[48 + packets * 16];
        void W(int at, int v) => BinaryPrimitives.WriteInt32BigEndian(h.AsSpan(at), v);
        W(0, 1); W(4, (int)++_sequence); W(8, 0x10001); W(12, input ? 1 : 0); W(16, (int)endpoint);
        W(24, length); W(32, packets);
        setup?.CopyTo(h, 40);
        for (int i = 0; i < packets; i++) { W(48 + i * 16, i * 96); W(52 + i * 16, 96); }
        _net.Write(h);
        return _sequence;
    }

    private (int Status, byte[] Data) Control(byte type, byte request, ushort value, ushort index, ushort length)
    {
        Submit((type & 0x80) != 0, 0, length, 0, [type, request, (byte)value, (byte)(value >> 8), (byte)index, 0, (byte)length, (byte)(length >> 8)]);
        byte[] h = Read(48);
        return (Int(h, 20), (type & 0x80) != 0 ? Read(Int(h, 24)) : []);
    }

    private static float[] Ramp(int start) => [.. Enumerable.Range(start, 480).Select(i => i / 32767f)];

    [Fact]
    public void Configuration_lengths_are_consistent()
    {
        byte[] c = UsbMicDescriptors.Configuration;
        Assert.Equal(c.Length, c[2] | c[3] << 8);
        int at = 0, control = 0;
        while (at < c.Length)
        {
            Assert.True(c[at] >= 2);
            if (at is >= 18 and < 57) control += c[at];
            at += c[at];
        }
        Assert.Equal(c.Length, at);
        Assert.Equal(39, control);
    }

    [Fact]
    public void Enumerates_and_refuses_unknown_requests()
    {
        Import();
        Assert.True(_server.Connected);
        Assert.Equal(UsbMicDescriptors.Device, Control(0x80, 6, 0x0100, 0, 18).Data);
        Assert.Equal(9, Control(0x80, 6, 0x0200, 0, 9).Data.Length);
        Assert.Equal(UsbMicDescriptors.Configuration, Control(0x80, 6, 0x0200, 0, 255).Data);
        Assert.Equal("MicPilot", Encoding.Unicode.GetString(Control(0x80, 6, 0x0302, 0, 255).Data.AsSpan(2)));
        Assert.Equal(-32, Control(0x80, 6, 0x0600, 0, 10).Status);
        Assert.Equal(0, Control(0x00, 9, 1, 0, 0).Status);
        Assert.False(_server.Streaming);
        Assert.Equal(0, Control(0x01, 11, 1, 1, 0).Status);
        Assert.Equal([1], Control(0x81, 10, 0, 1, 1).Data);
        Assert.True(_server.Streaming);
    }

    [Fact]
    public void Audio_arrives_complete_and_in_order()
    {
        Import();
        Control(0x01, 11, 1, 1, 0);
        for (int i = 0; i < 4; i++) Submit(true, 1, 960, 10);
        Control(0x80, 8, 0, 0, 1); // makes sure the requests were taken in
        int next = 0;
        for (int i = 0; i < 4; i++)
        {
            _server.Push(Ramp(i * 480));
            byte[] h = Read(48);
            Assert.Equal((0, 960, 10), (Int(h, 20), Int(h, 24), Int(h, 32)));
            byte[] data = Read(960);
            for (int s = 0; s < 480; s++) Assert.Equal(next++, BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(s * 2)));
            Assert.Equal(96, Int(Read(160), 8));
        }
        Assert.Equal(0, _server.DroppedSamples);
    }

    [Fact]
    public void Windows_volume_range_never_boosts()
    {
        Import();
        short Get(byte request) => BinaryPrimitives.ReadInt16LittleEndian(Feature(request));
        Assert.Equal(0, Get(0x81));
        Assert.Equal(-60 * 256, Get(0x82));
        Assert.Equal(0, Get(0x83));
        Assert.Equal(-32, Control(0xA1, 0x81, 0x0700, 0x0000, 2).Status);
    }

    private byte[] Feature(byte request)
    {
        Submit(true, 0, 2, 0, [0xA1, request, 0, 2, 0, 3, 2, 0]);
        return Read(Int(Read(48), 24));
    }

    [Fact]
    public void Cancelling_a_request_is_confirmed_and_it_is_not_answered()
    {
        Import();
        Control(0x01, 11, 1, 1, 0);
        uint target = Submit(true, 1, 960, 10);
        byte[] h = new byte[48];
        BinaryPrimitives.WriteInt32BigEndian(h, 2);
        BinaryPrimitives.WriteUInt32BigEndian(h.AsSpan(4), ++_sequence);
        BinaryPrimitives.WriteUInt32BigEndian(h.AsSpan(20), target);
        _net.Write(h);
        byte[] r = Read(48);
        Assert.Equal((4, -104), (Int(r, 0), Int(r, 20)));
        _server.Push(Ramp(0));
        Assert.Equal([1], Control(0x81, 10, 0, 1, 1).Data); // next reply is this one, not audio
    }

    [Fact]
    public void Can_be_plugged_in_again_after_a_disconnect()
    {
        Import();
        _tcp.Close();
        Assert.True(SpinWait.SpinUntil(() => !_server.Connected, 2000));
        using var again = new TcpClient("127.0.0.1", _server.Port);
        byte[] bus = new byte[32];
        Encoding.ASCII.GetBytes(UsbMicServer.BusId, bus);
        again.GetStream().Write([0x01, 0x11, 0x80, 0x03, 0, 0, 0, 0, .. bus]);
        byte[] reply = new byte[320];
        again.GetStream().ReadExactly(reply);
        Assert.Equal(0, reply[7]);
    }
}
