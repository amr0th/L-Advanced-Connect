using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;

namespace LAdvancedConnect.Core;

/// <summary>
/// Only what pictures need. The HydroShift II takes its pump commands (0x60 to 0x62 and 0xF9 to 0xFC) on the same channel,
/// so they are left out on purpose: this program cannot send them.
/// </summary>
public enum LcdCommand : byte
{
    GetVersion = 0x0A,
    Brightness = 0x0E,
    FrameRate = 0x0F,
    StopClock = 0x34,
    PushJpg = 0x65,
    PushPng = 0x66,
    PlayVideo = 0x79,
    QueryBlock = 0x7A,
    StopPlay = 0x7B,
}

/// <summary>Packets for the VID 1CBE screens: a 512-byte encrypted header, then the clear payload.</summary>
public sealed class LcdProtocol
{
    public const int HeaderLength = 512;
    private const int PlainLength = 500;
    private const int CipherLength = 504;
    private static readonly byte[] Key = "slv3tuzx"u8.ToArray();

    private readonly Stopwatch clock = Stopwatch.StartNew();
    private uint last;

    public static byte[] Header(LcdCommand command, uint timestampMs, ReadOnlySpan<byte> parameters)
    {
        var plain = new byte[PlainLength];
        plain[0] = (byte)command;
        plain[2] = 0x1A;
        plain[3] = 0x6D;
        BinaryPrimitives.WriteUInt32LittleEndian(plain.AsSpan(4), timestampMs);
        parameters.CopyTo(plain.AsSpan(8));

        using var des = DES.Create();
        des.Key = Key;
        var header = new byte[HeaderLength];
        des.EncryptCbc(plain, Key, header.AsSpan(0, CipherLength), PaddingMode.PKCS7);
        header[510] = 0xA1;
        header[511] = 0x1A;
        return header;
    }

    /// <summary>Timestamps must always increase.</summary>
    private uint Tick() => last = Math.Max((uint)clock.ElapsedMilliseconds, last + 1);

    public byte[] Command(LcdCommand command, params byte[] parameters) => Header(command, Tick(), parameters);

    public byte[] WithPayload(LcdCommand command, byte[] payload, byte flag = 0)
    {
        var length = new byte[5];
        length[4] = flag;
        BinaryPrimitives.WriteInt32BigEndian(length, payload.Length);
        return [.. Header(command, Tick(), length), .. payload];
    }
}
