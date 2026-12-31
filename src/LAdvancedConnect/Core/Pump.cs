namespace LAdvancedConnect.Core;

/// <summary>Speeds and packets for the pump of the wireless HydroShift II. The numbers come from lian-li-linux (MIT, see THIRD-PARTY.txt).</summary>
public static class PumpProtocol
{
    public const int MinimumRpm = 1600;
    /// <summary>Round block (LCD-C, type 10) and square block (LCD-S, type 11).</summary>
    public static int MaximumRpm(WirelessDevice device) => device.Type == 11 ? 3200 : 2500;

    /// <summary>0% is the slowest speed the maker allows, and not a stopped pump.</summary>
    public static int Rpm(WirelessDevice device, double percent) =>
        (int)Math.Round(MinimumRpm + Math.Clamp(double.IsFinite(percent) ? percent : 100, 0, 100) / 100 * (MaximumRpm(device) - MinimumRpm), MidpointRounding.AwayFromZero);

    /// <summary>What the pump takes in place of a speed: the lower, the faster.</summary>
    public static ushort Timer(WirelessDevice device, int wanted)
    {
        float rpm = Math.Clamp(wanted, MinimumRpm, MaximumRpm(device));
        var timer = device.Type == 11
            ? rpm switch
            {
                <= 1800 => 1590f - (rpm - 1600f) * 0.95f,
                <= 2000 => 1400f - (rpm - 1800f),
                <= 2200 => 1200f - (rpm - 2000f),
                <= 2400 => 1000f - (rpm - 2200f),
                <= 2600 => 800f - (rpm - 2400f),
                <= 2800 => 580f - (rpm - 2600f) * 1.11f,
                <= 3000 => 330f - (rpm - 2800f) * 1.2f,
                _ => 90f - (rpm - 3000f) * 0.45f,
            }
            : rpm switch
            {
                <= 1720 => 1500f - (rpm - 1600f) * 1.667f,
                <= 1870 => 1300f - (rpm - 1720f) * 2f,
                <= 2000 => 1000f - (rpm - 1870f) * 1.23f,
                <= 2300 => 840f - (rpm - 2000f) * 2f,
                <= 2400 => 240f - (rpm - 2300f) * 1.8f,
                _ => 60f - (rpm - 2400f) * 0.5f,
            };
        return (ushort)Math.Max(0, timer);
    }

    /// <summary>The pump shares its command (33) with the screen of the block, so the choices for the screen go along.</summary>
    public static byte[] Parameters(WirelessDevice device, int position, int rpm, Reading r, ScreenOptions screen)
    {
        var data = WirelessProtocol.Header(device, 33, position);
        var p = data.AsSpan(18, 32);
        double?[] sensors = [r.CpuTemperature, r.CpuLoad, r.GpuTemperature, r.GpuLoad];
        for (var i = 0; i < 4; i++)
        {
            p[i] = (byte)Math.Clamp(sensors[i] ?? 0, 0, 99);
            p[8 + i] = (byte)(sensors[i] is null ? 0 : 1);
        }
        p[6] = 3; // seconds each value is shown
        p[7] = 1;
        p.Slice(13, 12).Fill(255); // three white colours for the text
        p[25] = (byte)Math.Clamp(screen.Brightness, 0, 100);
        p[26] = 1;
        p[27] = 0; // theme
        var timer = Timer(device, rpm);
        (p[28], p[29]) = ((byte)(timer >> 8), (byte)timer);
        p[30] = (byte)(screen.Turn / 90 & 3);
        return data;
    }

    /// <summary>Lets the block take its values by radio. It answers with the same number in its record.</summary>
    public static byte[] TakeWireless(WirelessDevice device, int position, byte sequence)
    {
        var data = WirelessProtocol.Header(device, 25, position);
        data[17] = sequence;
        return data;
    }

    public static byte Next(byte sequence) => sequence <= 253 ? (byte)(sequence + 1) : (byte)1;
}

/// <summary>Keeps one pump on its profile, once a second, the way lian-li-linux does.</summary>
public sealed class PumpControl
{
    /// <summary>For a pump that no longer has a profile: half of 255.</summary>
    private const double HeldPercent = 128 / 2.55;
    private readonly FollowedTemperature temperature = new(1);
    private byte? sequence;
    private long switched;
    private bool acknowledged;

    public int Rpm { get; private set; }
    /// <summary>There is no temperature to follow, so the pump runs at full speed.</summary>
    public bool IsFallback { get; private set; }

    /// <param name="chosen">False once the user takes the profile away.</param>
    /// <param name="profile">Null when the chosen profile no longer exists: full speed.</param>
    /// <param name="now">Milliseconds, on the clock of <see cref="Reading.At"/>.</param>
    public void Step(WirelessHub hub, IReadOnlyList<WirelessDevice> all, WirelessDevice device, bool chosen, FanProfile? profile, Reading reading, ScreenOptions screen, long now)
    {
        acknowledged |= sequence is { } asked && device.Sequence == asked;
        if (!acknowledged && (sequence is null || now - switched >= 2000))
        {
            sequence = PumpProtocol.Next(sequence ?? device.Sequence);
            switched = now;
            hub.LetPumpTakeWireless(all, device, sequence.Value);
        }
        Rpm = PumpProtocol.Rpm(device, chosen ? Percent(profile, reading, now) : HeldPercent);
        if (!chosen) IsFallback = false;
        hub.SetPump(all, device, Rpm, reading, screen);
    }

    private double Percent(FanProfile? profile, Reading r, long now)
    {
        IsFallback = false;
        if (profile is { Fixed: true }) return profile.FixedPercent;
        var current = temperature.Update(r, now);
        IsFallback = profile is null || current is null;
        return IsFallback ? 100 : profile!.SpeedAt(current!.Value);
    }
}
