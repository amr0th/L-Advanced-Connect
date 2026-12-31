using System.Buffers.Binary;

namespace LAdvancedConnect.Core;

/// <param name="Type">Kind of receiver: 0 for fans, 1 to 9 light strips, 10 and 11 water blocks, 255 the sender itself.</param>
/// <param name="Pwm">0 to 255 for each of the four fans.</param>
public sealed record WirelessDevice(string Mac, string MasterMac, byte Channel, byte Slot, byte Type, int FanCount, byte[] FanModels, int[] Rpm, byte[] Pwm, uint Effect, int Firmware, byte Flags = 0, byte Sequence = 0)
{
    // Flags: 0x80 and 0x40 follow the motherboard's lights, 0x20 a PWM cable is connected, 0x10 a speed cable is connected.
    public bool IsSender => Type == 255;
    /// <summary>Water blocks also carry a pump. It has a command of its own (33): see <see cref="PumpProtocol"/>.</summary>
    public bool IsPump => Type is 10 or 11;
    public int PumpRpm => IsPump ? Rpm[3] : 0;
    public bool HasFans => (Type == 0 || IsPump) && FanCount is > 0 and <= 4;

    public string Model => Type switch
    {
        >= 1 and <= 9 => "Strimer Wireless",
        10 or 11 => "HydroShift II (pump and fans)",
        65 => "Lancool 217",
        66 => "Vector V150",
        255 => "Sender",
        _ => FanModels[0] switch
        {
            >= 20 and < 27 => "UNI FAN SL V3",
            >= 27 and < 36 => "UNI FAN TL V2",
            >= 36 and < 40 => "UNI FAN SL-INF",
            40 => "RL120",
            41 or 42 => "UNI FAN CL",
            >= 43 and <= 50 => "UNI FAN SL-INF V3",
            > 50 and < 59 => "UNI FAN TL V3",
            > 58 and < 63 => "UNI FAN SL V4",
            63 => "UNI FAN P28 V2",
            126 or 127 => "UNI FAN CL V2",
            _ => $"Fans (type {FanModels[0]})",
        },
    };

    public int LedCount => Type switch
    {
        1 => 116, 2 => 132, 3 => 174, 4 => 88, 65 => 96, 66 => 88,
        10 or 11 => 24 + 24 * FanCount,
        0 => FanCount * FanModels[0] switch
        {
            >= 20 and < 27 => 40,
            >= 59 and < 63 => 52,
            >= 36 and < 40 or >= 43 and <= 50 => 44,
            41 or 42 or 126 or 127 => 24,
            63 => 9,
            _ => 26,
        },
        _ => 0,
    };

    /// <summary>Slowest speed that turns these fans, in percent. Zero stops them, except on a radiator.</summary>
    public int MinimumPercent => IsPump ? 10 : FanModels[0] switch
    {
        >= 20 and < 27 or >= 59 and < 63 => 14,
        >= 27 and < 40 or > 50 and < 59 => 11,
        63 => 8,
        _ => 10,
    };

    public bool IsCl => Type == 0 && FanModels[0] is 41 or 42 or 126 or 127;
}

/// <summary>An animation the receiver stores and repeats by itself.</summary>
/// <param name="Id">The receiver reports it back once it has the animation.</param>
/// <param name="Interval">Milliseconds between frames.</param>
public sealed record WirelessLight(uint Id, int LedCount, int Frames, double Interval, byte[] Data)
{
    public const int MaxData = 12288;

    public static WirelessLight Create(LightLook look, int ledCount, uint id)
    {
        var period = LightEffects.Period(look) * 1000;
        var wanted = (int)Math.Clamp(period / 40, 20, 150);
        // When the picture moves a whole number of lights each frame, the next frame repeats the last one and packs well.
        IEnumerable<int> choices = LightEffects.IsStill(look.Effect) ? [1]
            : Enumerable.Range(1, wanted).Where(n => n >= 10 && ledCount * 2 % n == 0).Concat([wanted, wanted * 3 / 4, wanted / 2, wanted / 3, wanted / 4, wanted / 6, 1]).Distinct().OrderDescending();
        foreach (var frames in choices)
        {
            var colors = new byte[frames * ledCount * 3];
            for (var f = 0; f < frames; f++)
            {
                var frame = LightEffects.Frame(look, (double)f / frames, ledCount);
                for (var i = 0; i < ledCount; i++)
                {
                    var at = (f * ledCount + i) * 3;
                    (colors[at], colors[at + 1], colors[at + 2]) = ((byte)(frame[i] >> 16), (byte)(frame[i] >> 8), (byte)frame[i]);
                }
            }
            var data = TinyUz.Compress(colors);
            if (data.Length <= MaxData || frames == 1) return new WirelessLight(id, ledCount, frames, period / frames, data);
        }
        throw new InvalidOperationException("A single frame always fits.");
    }
}

/// <summary>Packets of the L-Wireless sender (0416:8040) and receiver (0416:8041). They are clear, 64 bytes each.</summary>
public static class WirelessProtocol
{
    public const byte Channel = 8;
    public const int PageLength = 434, PerPage = 10;
    private const int Record = 42;
    private const byte Marker = 28;

    public static byte[] AskSender() => Packet(0x11, Channel);
    public static byte[] AskList(int pages) => Packet(0x10, (byte)pages);
    private static byte[] Packet(byte command, byte value) { var p = new byte[64]; (p[0], p[1]) = (command, value); return p; }

    /// <summary>The sender's own address, or null if the reply is something else.</summary>
    public static string? Sender(ReadOnlySpan<byte> reply) =>
        reply.Length >= 13 && reply[0] == 0x11 && reply.Slice(1, 6).ContainsAnyExcept((byte)0) ? Mac(reply.Slice(1, 6)) : null;

    public static string Mac(ReadOnlySpan<byte> bytes) => Convert.ToHexString(bytes);

    public static (int Total, List<WirelessDevice> Devices)? List(ReadOnlySpan<byte> reply)
    {
        if (reply.Length < 4 || reply[0] != 0x10) return null;
        var devices = new List<WirelessDevice>();
        for (int i = 0, at = 4; i < reply[1] && at + Record <= reply.Length; i++, at += Record)
        {
            var r = reply.Slice(at, Record);
            if (r[41] != Marker) continue;
            // The high half of each speed holds flags and the firmware version.
            var rpm = new int[4];
            for (var f = 0; f < 4; f++) rpm[f] = (r[28 + f * 2] & 0x0F) << 8 | r[29 + f * 2];
            devices.Add(new WirelessDevice(Mac(r[..6]), Mac(r.Slice(6, 6)), r[12], r[13], r[18], r[19] >= 10 ? r[19] - 10 : r[19], r.Slice(24, 4).ToArray(),
                rpm, r.Slice(36, 4).ToArray(), BinaryPrimitives.ReadUInt32BigEndian(r[20..]), (r[32] & 0xF0) + (r[34] >> 4), (byte)(r[28] & 0xF0), r[40]));
        }
        return (reply[1], devices);
    }

    /// <param name="position">Position of the device among those bound to this sender, from 1. Zero would unbind it.</param>
    public static byte[] Speed(WirelessDevice device, int position, ReadOnlySpan<byte> pwm)
    {
        var data = Header(device, 16, position);
        pwm[..4].CopyTo(data.AsSpan(17));
        return data;
    }

    /// <summary>The start of every command to one device of this sender. The rest is zero.</summary>
    public static byte[] Header(WirelessDevice device, byte command, int position)
    {
        if (position is < 1 or > 12) throw new ArgumentOutOfRangeException(nameof(position));
        if (device.Slot is < 1 or > 13) throw new ArgumentException("The receiver has no valid slot.", nameof(device));
        var data = new byte[240];
        (data[0], data[1]) = (18, command);
        Convert.FromHexString(device.Mac).CopyTo(data, 2);
        Convert.FromHexString(device.MasterMac).CopyTo(data, 8);
        data[14] = device.Slot;
        data[15] = Channel;
        data[16] = (byte)position;
        return data;
    }

    /// <summary>What L-Connect tells every receiver once a second: the sender is present, and the date and time. It carries no speed.</summary>
    public static byte[] Presence(string master, DateTime now)
    {
        var data = new byte[240];
        (data[0], data[1]) = (18, 20);
        Convert.FromHexString(master).CopyTo(data, 8);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(46), (ushort)now.Year);
        (data[48], data[49], data[50], data[51], data[52]) = ((byte)now.Month, (byte)now.Day, (byte)now.Hour, (byte)now.Minute, (byte)now.Second);
        return data;
    }

    /// <summary>The first piece describes the animation; the others carry it, 220 bytes at a time.</summary>
    public static IEnumerable<byte[]> Light(WirelessDevice device, WirelessLight light)
    {
        const int piece = 220;
        var count = (light.Data.Length + piece - 1) / piece;
        for (var i = 0; i <= count; i++)
        {
            var data = new byte[240];
            (data[0], data[1]) = (18, 32);
            Convert.FromHexString(device.Mac).CopyTo(data, 2);
            Convert.FromHexString(device.MasterMac).CopyTo(data, 8);
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(14), light.Id);
            (data[18], data[19]) = ((byte)i, (byte)(count + 1));
            if (i == 0)
            {
                BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(20), light.Data.Length);
                BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(25), (ushort)light.Frames);
                data[27] = (byte)light.LedCount;
                BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(32), (ushort)light.Interval);
                data[34] = (byte)(light.Interval * 100 % 100);
            }
            else light.Data.AsSpan((i - 1) * piece, Math.Min(piece, light.Data.Length - (i - 1) * piece)).CopyTo(data.AsSpan(20));
            yield return data;
        }
    }

    /// <summary>Radio data goes to the sender in four parts.</summary>
    public static IEnumerable<byte[]> Parts(WirelessDevice device, byte[] data) => Parts(device.Channel, device.Slot, data);

    public static IEnumerable<byte[]> Parts(byte channel, byte slot, byte[] data)
    {
        for (var i = 0; i < data.Length / 60; i++)
        {
            var part = new byte[64];
            (part[0], part[1], part[2], part[3]) = (0x10, (byte)i, channel, slot);
            data.AsSpan(i * 60, 60).CopyTo(part.AsSpan(4));
            yield return part;
        }
    }
}

/// <summary>Lists the wireless devices and sets the speeds of fans and pumps. It never binds or unbinds. Not thread safe.</summary>
public sealed class WirelessHub(IBulkPipe sender, IBulkPipe receiver) : IDisposable
{
    private (string Mac, byte Command, long At)? sent;
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromMilliseconds(250);
    private int pages = 1;
    private string? address;

    public string Address => address ??= FindAddress();

    private string FindAddress()
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            sender.Write(WirelessProtocol.AskSender());
            if (Receive(sender, 64) is { } reply && WirelessProtocol.Sender(reply) is { } found) return found;
        }
        throw new IOException("The wireless sender did not answer.");
    }

    /// <summary>Every device in range, in the receiver's order. Null when this reading was lost, which is normal now and then.</summary>
    public List<WirelessDevice>? List()
    {
        receiver.Write(WirelessProtocol.AskList(pages));
        if (Receive(receiver, WirelessProtocol.PageLength * pages) is not { } reply || WirelessProtocol.List(reply) is not { } list) return null;
        pages = Math.Clamp((list.Total + WirelessProtocol.PerPage - 1) / WirelessProtocol.PerPage, 1, 4);
        return list.Devices;
    }

    public bool IsMine(WirelessDevice device) => !device.IsSender && device.MasterMac == Address;

    public void SendPresence()
    {
        Send(WirelessProtocol.Channel, 0xFF, WirelessProtocol.Presence(Address, DateTime.Now));
    }

    public bool SetSpeed(IReadOnlyList<WirelessDevice> all, WirelessDevice device, double percent) =>
        SetLevel(all, device, (byte)Math.Round(Math.Clamp(double.IsFinite(percent) ? percent : 100, 0, 100) * 2.55));

    /// <summary>Always sends, because fans that hear nothing can go back to a speed of their own. Returns whether they still report another speed.</summary>
    public bool SetLevel(IReadOnlyList<WirelessDevice> all, WirelessDevice device, byte wanted)
    {
        if (!device.HasFans) throw new ArgumentException("This device has no fans that can be controlled.", nameof(device));
        if (!IsMine(device)) throw new ArgumentException("The device is bound to another sender.", nameof(device));
        var level = Level(device, wanted);
        // L-Connect 3 fills the four places, whatever the number of fans. (lian-li-linux does not.)
        Send(device, WirelessProtocol.Speed(device, Position(all, device), [level, level, level, level]));
        return device.Pwm.Take(device.FanCount).Any(p => Math.Abs(p - level) > 5 || (level <= 10 && p != level));
    }

    private int Position(IReadOnlyList<WirelessDevice> all, WirelessDevice device) => all.Where(IsMine).ToList().FindIndex(d => d.Mac == device.Mac) + 1;

    private void Send(WirelessDevice device, byte[] data) => Send(device.Channel, device.Slot, data);

    /// <summary>A device that hears a message too soon after one for another device can mix the two, so each new kind or device waits a little.</summary>
    private void Send(byte channel, byte slot, byte[] data)
    {
        var (target, command) = (WirelessProtocol.Mac(data.AsSpan(2, 6)), data[1]);
        if (sent is { } last && (last.Mac, last.Command) != (target, command) && last.At + (last.Command == 32 ? 10 : 5) - Environment.TickCount64 is > 0 and var wait) Thread.Sleep((int)wait);
        foreach (var part in WirelessProtocol.Parts(channel, slot, data)) { sender.Write(part); Thread.Sleep(1); }
        sent = (target, command, Environment.TickCount64);
    }

    private void CheckPump(WirelessDevice device)
    {
        if (!device.IsPump) throw new ArgumentException("This device has no pump.", nameof(device));
        if (!IsMine(device)) throw new ArgumentException("The device is bound to another sender.", nameof(device));
    }

    /// <summary>Must be repeated once a second. The speed always stays inside the limits of the model.</summary>
    public void SetPump(IReadOnlyList<WirelessDevice> all, WirelessDevice device, int rpm, Reading reading, ScreenOptions screen)
    {
        CheckPump(device);
        Send(device, PumpProtocol.Parameters(device, Position(all, device), rpm, reading, screen));
    }

    public void LetPumpTakeWireless(IReadOnlyList<WirelessDevice> all, WirelessDevice device, byte sequence)
    {
        CheckPump(device);
        Send(device, PumpProtocol.TakeWireless(device, Position(all, device), sequence));
    }

    /// <summary>Stores an animation in the receiver. It does not touch the speed of any fan or pump.</summary>
    public void SetLight(WirelessDevice device, WirelessLight light)
    {
        if (!IsMine(device)) throw new ArgumentException("The device is bound to another sender.", nameof(device));
        if (device.LedCount == 0 || light.LedCount != device.LedCount) throw new ArgumentException("The number of LEDs does not match this device.", nameof(light));
        if (light.Data.Length > WirelessLight.MaxData) throw new ArgumentException("The animation is too large.", nameof(light));
        var first = true;
        foreach (var data in WirelessProtocol.Light(device, light))
        {
            for (var repeat = 0; repeat < (first ? 4 : 1); repeat++) // the description must not be lost
            {
                if (repeat > 0) Thread.Sleep(20);
                Send(device, data);
            }
            first = false;
        }
    }

    /// <summary>Applies the limits of the fan. Zero stops it, but never on the radiator, which cools the processor.</summary>
    public static byte Level(WirelessDevice device, byte wanted)
    {
        var level = wanted == 0 && !device.IsPump ? wanted : Math.Max(wanted, (byte)(device.MinimumPercent / 100f * 255));
        return device.IsCl && level is >= 153 and <= 155 ? (byte)(level == 155 ? 156 : 152) : level; // L-Connect avoids these on CL fans
    }

    private static byte[]? Receive(IBulkPipe pipe, int length)
    {
        var result = new List<byte>(length);
        var deadline = DateTime.UtcNow + ReplyTimeout;
        while (result.Count < length && deadline - DateTime.UtcNow is { TotalMilliseconds: >= 1 } left)
        {
            var buffer = new byte[(length - result.Count + 63) / 64 * 64]; // whole USB packets
            if (pipe.Read(buffer, left) is not { } count) break;
            result.AddRange(buffer.AsSpan(0, count));
        }
        return result.Count > 0 ? [.. result] : null;
    }

    public void Dispose()
    {
        sender.Dispose();
        receiver.Dispose();
    }
}
