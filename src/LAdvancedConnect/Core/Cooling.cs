namespace LAdvancedConnect.Core;

/// <summary>The temperature a curve follows: the hottest of CPU and GPU. The rules come from lian-li-linux (MIT, see THIRD-PARTY.txt).</summary>
/// <param name="weight">How much a new reading counts against the last one: 1 for none of the last.</param>
public sealed class FollowedTemperature(double weight)
{
    /// <summary>Without a good temperature for this long, everything that follows a curve goes to full speed.</summary>
    public const int GraceMilliseconds = 5000;
    private (long At, double Value)? last;
    private bool isLost;

    /// <summary>The temperature came back in the last <see cref="Update"/>.</summary>
    public bool HasRecovered { get; private set; }

    /// <summary>Null when there is nothing good to follow. The graphics card cannot stand in for the processor.</summary>
    /// <param name="now">Milliseconds, on the clock of <see cref="Reading.At"/>.</param>
    public double? Update(Reading r, long now)
    {
        static bool IsGood(double? value) => value is > 0 and <= 100;
        var isGood = IsGood(r.CpuTemperature) && now - r.At < GraceMilliseconds;
        HasRecovered = isLost && isGood;
        if (isGood && (last is null || r.At > last.Value.At))
        {
            var hottest = Math.Max(r.CpuTemperature!.Value, IsGood(r.GpuTemperature) ? r.GpuTemperature!.Value : 0);
            last = (r.At, last is { } before && now - before.At < GraceMilliseconds ? weight * hottest + (1 - weight) * before.Value : hottest);
        }
        var current = last is { } known && now - known.At < GraceMilliseconds ? known.Value : (double?)null;
        isLost = current is null;
        return current;
    }
}

/// <summary>Decides the speed of the fans of one device, once a second.</summary>
public sealed class FanControl(WirelessDevice device)
{
    private const double HoldDegrees = 1;
    private const int HoldLevel = 5;
    // Fans on a radiator follow the temperature directly. The others smooth it, and ignore very small changes.
    private readonly FollowedTemperature temperature = new(device.IsPump ? 1 : 0.3);
    private readonly bool isDirect = device.IsPump;
    private (byte Level, double? Temperature)? last;

    public bool IsFallback { get; private set; }

    /// <returns>From 0 to 255, before the limits of the fan.</returns>
    public byte Next(FanProfile profile, Reading reading, long now)
    {
        IsFallback = false;
        byte level;
        double? current = null;
        if (profile.Fixed) level = (byte)Math.Round(Math.Clamp(profile.FixedPercent, 0, 100) * 2.55);
        else if ((current = temperature.Update(reading, now)) is { } t)
        {
            level = (byte)((float)Math.Clamp(profile.SpeedAt(t), 0, 100) * 2.55f);
            if (!isDirect && !temperature.HasRecovered && last is { } before && Math.Abs(level - before.Level) < HoldLevel && before.Temperature is { } then && Math.Abs(t - then) < HoldDegrees) level = before.Level;
        }
        else (level, IsFallback) = (255, true);
        if (last is null || last.Value.Level != level) last = (level, current ?? last?.Temperature);
        return level;
    }
}
