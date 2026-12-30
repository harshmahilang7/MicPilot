using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace MultiMic.Core.VirtualMic;

/// <summary>
/// Serves the virtual microphone over USB/IP to the driver on this PC. Reachable from this
/// PC only. Audio requests from Windows are answered as frames are pushed in, so the engine's
/// clock is the clock of the microphone.
/// </summary>
public sealed class UsbMicServer : IDisposable
{
    public const string BusId = "1-1";
    private const int HeaderSize = 48, IsoSize = 16, MaxTransfer = 1 << 20, MaxPackets = 1024;
    private const int Refused = -32 /* EPIPE */, Cancelled = -104 /* ECONNRESET */;
    private const int MaxQueued = AudioFormat.FrameSamples * 4;

    private sealed record IsoRequest(uint Sequence, int StartFrame, int[] Offsets, int[] Lengths);

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _gate = new();
    private readonly LinkedList<IsoRequest> _waiting = [];
    private readonly short[] _queue = new short[MaxQueued];
    private int _queueRead, _queued;
    private Socket? _driver;
    private readonly UsbMicDescriptors.State _state = new();
    private float _gain = 1;

    public UsbMicServer()
    {
        _listener.Start(4);
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Task.Run(AcceptAsync);
    }

    public int Port { get; }
    /// <summary>The driver has the microphone plugged in.</summary>
    public bool Connected { get { lock (_gate) return _driver is not null; } }
    /// <summary>Some app is recording from the microphone.</summary>
    public bool Streaming { get { lock (_gate) return _driver is not null && _state.Alternate != 0; } }
    public long DroppedSamples { get; private set; }

    /// <summary>Hands over one frame and answers every request that can now be filled.</summary>
    public void Push(ReadOnlySpan<float> samples)
    {
        lock (_gate)
        {
            if (_driver is null || _state.Alternate == 0) { _queued = 0; return; }
            float target = _state.Gain;
            foreach (float s in samples)
            {
                _gain += Math.Clamp(target - _gain, -1f / AudioFormat.FrameSamples, 1f / AudioFormat.FrameSamples);
                if (_queued == MaxQueued) { _queueRead = (_queueRead + 1) % MaxQueued; _queued--; DroppedSamples++; }
                _queue[(_queueRead + _queued++) % MaxQueued] = (short)MathF.Round(Math.Clamp(s * _gain, -1f, 1f) * short.MaxValue);
            }
            Answer();
        }
    }

    private void Answer()
    {
        while (_waiting.First is { } node)
        {
            IsoRequest r = node.Value;
            int bytes = r.Lengths.Sum(l => Math.Min(l, UsbMicDescriptors.BytesPerMs));
            if (_queued * 2 < bytes) return;
            _waiting.RemoveFirst();

            byte[] reply = new byte[HeaderSize + bytes + r.Lengths.Length * IsoSize];
            WriteReturn(reply, r.Sequence, 0, bytes, r.StartFrame, r.Lengths.Length);
            for (int i = 0; i < bytes / 2; i++)
            {
                BinaryPrimitives.WriteInt16LittleEndian(reply.AsSpan(HeaderSize + i * 2), _queue[_queueRead]);
                _queueRead = (_queueRead + 1) % MaxQueued;
                _queued--;
            }
            Span<byte> iso = reply.AsSpan(HeaderSize + bytes);
            for (int i = 0; i < r.Lengths.Length; i++, iso = iso[IsoSize..])
            {
                BinaryPrimitives.WriteInt32BigEndian(iso, r.Offsets[i]);
                BinaryPrimitives.WriteInt32BigEndian(iso[4..], r.Lengths[i]);
                BinaryPrimitives.WriteInt32BigEndian(iso[8..], Math.Min(r.Lengths[i], UsbMicDescriptors.BytesPerMs));
            }
            Send(reply);
        }
    }

    // Called with the lock held, which also keeps replies in order.
    private void Send(byte[] data)
    {
        try { _driver?.Send(data); }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { /* the reader notices and cleans up */ }
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                Socket socket = await _listener.AcceptSocketAsync(_stop.Token);
                socket.NoDelay = true;
                socket.SendTimeout = 1000;
                _ = Task.Run(() => ServeAsync(socket));
            }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { await Task.Delay(100); }
        }
    }

    private async Task ServeAsync(Socket socket)
    {
        using var stream = new NetworkStream(socket, ownsSocket: true);
        bool owner = false;
        try
        {
            byte[] head = new byte[8];
            await stream.ReadExactlyAsync(head, _stop.Token);
            ushort code = BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(2));
            if (code == 0x8005) { await stream.WriteAsync(DeviceList(), _stop.Token); return; }
            if (code != 0x8003) return;

            byte[] wanted = new byte[32];
            await stream.ReadExactlyAsync(wanted, _stop.Token);
            lock (_gate)
            {
                owner = _driver is null && Encoding.ASCII.GetString(wanted).TrimEnd('\0') == BusId;
                if (owner)
                {
                    _driver = socket;
                    _state.Reset();
                    _waiting.Clear();
                    _queued = 0;
                }
            }
            await stream.WriteAsync(ImportReply(owner), _stop.Token);
            if (owner) await TransfersAsync(stream);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or InvalidDataException) { }
        finally
        {
            if (owner) lock (_gate) { _driver = null; _state.Reset(); _waiting.Clear(); }
        }
    }

    private async Task TransfersAsync(NetworkStream stream)
    {
        byte[] h = new byte[HeaderSize];
        while (true)
        {
            await stream.ReadExactlyAsync(h, _stop.Token);
            uint command = BinaryPrimitives.ReadUInt32BigEndian(h);
            uint sequence = BinaryPrimitives.ReadUInt32BigEndian(h.AsSpan(4));
            if (command == 2)
            {
                Unlink(sequence, BinaryPrimitives.ReadUInt32BigEndian(h.AsSpan(20)));
                continue;
            }
            if (command != 1) throw new InvalidDataException("unknown command");

            bool input = BinaryPrimitives.ReadUInt32BigEndian(h.AsSpan(12)) == 1;
            uint endpoint = BinaryPrimitives.ReadUInt32BigEndian(h.AsSpan(16));
            int length = BinaryPrimitives.ReadInt32BigEndian(h.AsSpan(24));
            int startFrame = BinaryPrimitives.ReadInt32BigEndian(h.AsSpan(28));
            int packets = BinaryPrimitives.ReadInt32BigEndian(h.AsSpan(32));
            if (packets < 0) packets = 0; // -1 also means "not isochronous"
            if (length is < 0 or > MaxTransfer || packets > MaxPackets) throw new InvalidDataException("bad size");
            byte[] sent = new byte[input ? 0 : length];
            if (sent.Length > 0) await stream.ReadExactlyAsync(sent, _stop.Token);
            byte[] iso = new byte[packets * IsoSize];
            if (packets > 0) await stream.ReadExactlyAsync(iso, _stop.Token);

            lock (_gate)
            {
                if (endpoint == 0)
                {
                    byte[]? data = UsbMicDescriptors.Control(h.AsSpan(40, 8), sent, _state);
                    byte[] body = input && data is not null ? data[..Math.Min(data.Length, length)] : [];
                    byte[] reply = new byte[HeaderSize + body.Length];
                    WriteReturn(reply, sequence, data is null ? Refused : 0, input ? body.Length : length, 0, 0);
                    body.CopyTo(reply, HeaderSize);
                    Send(reply);
                }
                else if (input && endpoint == UsbMicDescriptors.StreamEndpoint && packets > 0)
                {
                    int[] offsets = new int[packets], lengths = new int[packets];
                    for (int i = 0; i < packets; i++)
                    {
                        offsets[i] = BinaryPrimitives.ReadInt32BigEndian(iso.AsSpan(i * IsoSize));
                        lengths[i] = Math.Max(0, BinaryPrimitives.ReadInt32BigEndian(iso.AsSpan(i * IsoSize + 4)));
                    }
                    _waiting.AddLast(new IsoRequest(sequence, startFrame, offsets, lengths));
                    Answer();
                }
                else
                {
                    byte[] reply = new byte[HeaderSize];
                    WriteReturn(reply, sequence, Refused, 0, 0, 0);
                    Send(reply);
                }
            }
        }
    }

    private void Unlink(uint sequence, uint target)
    {
        lock (_gate)
        {
            bool found = false;
            for (var node = _waiting.First; node is not null; node = node.Next)
                if (node.Value.Sequence == target) { _waiting.Remove(node); found = true; break; }
            byte[] reply = new byte[HeaderSize];
            BinaryPrimitives.WriteUInt32BigEndian(reply, 4);
            BinaryPrimitives.WriteUInt32BigEndian(reply.AsSpan(4), sequence);
            BinaryPrimitives.WriteInt32BigEndian(reply.AsSpan(20), found ? Cancelled : 0);
            Send(reply);
        }
    }

    private static void WriteReturn(Span<byte> b, uint sequence, int status, int actual, int startFrame, int packets)
    {
        BinaryPrimitives.WriteUInt32BigEndian(b, 3);
        BinaryPrimitives.WriteUInt32BigEndian(b[4..], sequence);
        BinaryPrimitives.WriteInt32BigEndian(b[20..], status);
        BinaryPrimitives.WriteInt32BigEndian(b[24..], actual);
        BinaryPrimitives.WriteInt32BigEndian(b[28..], startFrame);
        BinaryPrimitives.WriteInt32BigEndian(b[32..], packets);
    }

    private static byte[] DeviceRecord()
    {
        byte[] d = new byte[312];
        Encoding.ASCII.GetBytes("/multimic/" + BusId, d.AsSpan(0, 256));
        Encoding.ASCII.GetBytes(BusId, d.AsSpan(256, 32));
        BinaryPrimitives.WriteUInt32BigEndian(d.AsSpan(288), 1);
        BinaryPrimitives.WriteUInt32BigEndian(d.AsSpan(292), 1);
        BinaryPrimitives.WriteUInt32BigEndian(d.AsSpan(296), 2); // full speed
        BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(300), UsbMicDescriptors.VendorId);
        BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(302), UsbMicDescriptors.ProductId);
        BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(304), UsbMicDescriptors.Version);
        d[310] = 1; // configurations
        d[311] = 2; // interfaces
        return d;
    }

    private static byte[] ImportReply(bool ok)
    {
        byte[] head = [0x01, 0x11, 0x00, 0x03, 0, 0, 0, (byte)(ok ? 0 : 1)];
        return ok ? [.. head, .. DeviceRecord()] : head;
    }

    private static byte[] DeviceList() =>
        [0x01, 0x11, 0x00, 0x05, 0, 0, 0, 0, 0, 0, 0, 1, .. DeviceRecord(), 1, 1, 0, 0, 1, 2, 0, 0];

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        lock (_gate) _driver?.Dispose();
    }
}
