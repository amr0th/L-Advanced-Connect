using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;

namespace LAdvancedConnect.Core;

public enum LightKind { Motherboard = 0, Memory = 1, Gpu = 2, Cooler = 3, Strip = 4, Keyboard = 5, Mouse = 6, Other = -1, Screen = 100, Wireless = 101 }

/// <summary>A header where the user connects a strip and has to say how many lights it has.</summary>
public sealed record LightZone(int Index, string Name, int Maximum, int LedCount);

public sealed record LightDevice(uint Index, string Name, LightKind Kind, int LedCount)
{
    /// <summary>Address of a wireless device.</summary>
    public string? Mac { get; init; }
    /// <summary>Fans of a wireless device.</summary>
    public int FanCount { get; init; }
    public IReadOnlyList<LightZone> Zones { get; init; } = [];
    public string Key => Mac ?? Name;
    public bool IsOpenRgb => Kind is not (LightKind.Screen or LightKind.Wireless) && Mac is null;
}

/// <summary>Client for the OpenRGB SDK server. Speaks protocol 3, which every newer server still accepts.</summary>
public sealed class OpenRgbClient : IDisposable
{
    private const uint Protocol = 3;
    private const int MaxPacket = 8 << 20;
    private enum Packet : uint { Count = 0, Data = 1, Version = 40, ClientName = 50, ListUpdated = 100, ResizeZone = 1000, UpdateLeds = 1050, SetCustomMode = 1100 }

    private readonly TcpClient tcp;
    private readonly NetworkStream stream;
    /// <summary>The server found or lost a device since the last <see cref="Devices"/> call.</summary>
    public bool ListChanged { get; private set; }

    public OpenRgbClient(int port)
    {
        tcp = new TcpClient { NoDelay = true, ReceiveTimeout = 5000, SendTimeout = 5000 };
        try { tcp.Connect("127.0.0.1", port); }
        catch (SocketException e) { tcp.Dispose(); throw new IOException("OpenRGB is not answering.", e); }
        stream = tcp.GetStream();
        try
        {
            Ask(Packet.Version, 0, UInt(Protocol));
            Send(Packet.ClientName, 0, Encoding.ASCII.GetBytes("L-Advanced-Connect\0"));
        }
        catch { tcp.Dispose(); throw; }
    }

    /// <summary>The server closed the connection. Takes nothing from the stream, so another thread may be reading.</summary>
    public bool IsLost
    {
        get
        {
            try { return tcp.Client is not { } socket || socket.Poll(0, SelectMode.SelectRead) && socket.Receive(new byte[1], SocketFlags.Peek) == 0; }
            catch (SocketException e) { return e.SocketErrorCode != SocketError.TimedOut; } // the other thread took the data first
            catch (ObjectDisposedException) { return true; }
        }
    }

    public List<LightDevice> Devices()
    {
        ListChanged = false;
        var count = BinaryPrimitives.ReadUInt32LittleEndian(Ask(Packet.Count, 0, []));
        var devices = new List<LightDevice>();
        for (uint i = 0; i < Math.Min(count, 256); i++) devices.Add(Parse(i, Ask(Packet.Data, i, UInt(Protocol))));
        return devices;
    }

    /// <summary>Puts the device in the mode that shows the colours sent by <see cref="SetColors"/>.</summary>
    public void TakeControl(LightDevice device) => Send(Packet.SetCustomMode, device.Index, []);

    public void Resize(LightDevice device, LightZone zone, int count) => Send(Packet.ResizeZone, device.Index, [.. UInt((uint)zone.Index), .. UInt((uint)count)]);

    /// <summary>Colours are 0xRRGGBB.</summary>
    public void SetColors(LightDevice device, ReadOnlySpan<uint> colors)
    {
        var body = new byte[6 + colors.Length * 4];
        BinaryPrimitives.WriteInt32LittleEndian(body, body.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), (ushort)colors.Length);
        for (var i = 0; i < colors.Length; i++)
        {
            body[6 + i * 4] = (byte)(colors[i] >> 16);
            body[7 + i * 4] = (byte)(colors[i] >> 8);
            body[8 + i * 4] = (byte)colors[i];
        }
        Send(Packet.UpdateLeds, device.Index, body);
    }

    /// <summary>Reads notices the server sent on its own, so that they do not pile up.</summary>
    public void Drain()
    {
        while (Guard(() => stream.DataAvailable)) Receive();
    }

    public static LightDevice Parse(uint index, byte[] data)
    {
        var at = 0;
        uint U32() { var v = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at)); at += 4; return v; }
        ushort U16() { var v = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at)); at += 2; return v; }
        string Text() { int n = U16(); var s = Encoding.UTF8.GetString(data, at, n).TrimEnd('\0'); at += n; return s; }
        try
        {
            U32(); // total size
            var type = (int)U32();
            var name = Text();
            for (var i = 0; i < 5; i++) Text(); // vendor, description, version, serial, location
            int modes = U16();
            U32(); // active mode
            for (var i = 0; i < modes; i++)
            {
                Text();
                at += 12 * 4;
                int colors = U16();
                at += colors * 4;
            }
            int zones = U16();
            var resizable = new List<LightZone>();
            for (var i = 0; i < zones; i++)
            {
                var zone = Text();
                U32(); // type
                int least = (int)U32(), most = (int)U32(), lights = (int)U32();
                if (least != most) resizable.Add(new LightZone(i, zone, most, lights));
                int matrix = U16();
                at += matrix;
            }
            return new LightDevice(index, name, type is >= 0 and <= 6 ? (LightKind)type : LightKind.Other, U16()) { Zones = resizable.Count > 0 ? resizable : Array.Empty<LightZone>() };
        }
        catch (ArgumentOutOfRangeException e) { throw new IOException("OpenRGB sent data that could not be read.", e); }
    }

    private static byte[] UInt(uint value) { var b = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, value); return b; }

    private byte[] Ask(Packet packet, uint device, byte[] body)
    {
        Send(packet, device, body);
        while (true)
        {
            var (id, reply) = Receive();
            if (id == packet) return reply;
        }
    }

    private void Send(Packet packet, uint device, byte[] body)
    {
        var data = new byte[16 + body.Length];
        "ORGB"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), device);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), (uint)packet);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(12), body.Length);
        body.CopyTo(data, 16);
        Guard(() => { stream.Write(data); return true; });
    }

    private (Packet Id, byte[] Body) Receive()
    {
        var header = new byte[16];
        Guard(() => { stream.ReadExactly(header); return true; });
        var size = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(12));
        if (!header.AsSpan(0, 4).SequenceEqual("ORGB"u8) || size is < 0 or > MaxPacket) throw new IOException("The answer is not from OpenRGB.");
        var body = new byte[size];
        Guard(() => { stream.ReadExactly(body); return true; });
        var id = (Packet)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8));
        if (id == Packet.ListUpdated) ListChanged = true;
        return (id, body);
    }

    private static T Guard<T>(Func<T> action)
    {
        try { return action(); }
        catch (Exception e) when (e is SocketException or ObjectDisposedException or IOException) { throw new IOException("The connection to OpenRGB was lost.", e); }
    }

    public void Dispose() => tcp.Dispose();
}
