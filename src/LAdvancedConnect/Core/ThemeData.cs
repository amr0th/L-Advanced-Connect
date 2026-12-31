using System.Globalization;

namespace LAdvancedConnect.Core;

/// <param name="Text">As shown, without the unit, which themes draw themselves.</param>
/// <param name="Rate">0 to 1, for bars and rings.</param>
/// <param name="Known">False when this PC does not report the value.</param>
public readonly record struct ThemeValue(string Text, double Number, double Rate, bool Known);

/// <summary>Turns the data names used by L-Connect themes into the current values.</summary>
public static class ThemeData
{
    private const string Missing = "--";
    private static readonly CultureInfo Plain = CultureInfo.InvariantCulture, English = CultureInfo.GetCultureInfo("en-US");

    public static ThemeValue Get(string name, string sub, Reading r, DateTime now, bool fahrenheit)
    {
        double? free = r.RamTotalGb - r.RamUsedGb;
        var drive = Drive(r, sub);
        return name switch
        {
            "TIME" => Words(now.ToString(sub switch { "h:m" => "HH:mm", "h_12" => "hh", "h_24" => "HH", "m" => "mm", "s" => "ss", _ => "HH:mm:ss" }, Plain)),
            "DATE" => Words(sub switch
            {
                "Y" => now.ToString("yyyy", Plain), "M" => now.ToString("MM", Plain), "M_en" => now.ToString("MMM", English), "D" => now.ToString("dd", Plain),
                _ => now.ToString("yyyy-MM-dd", Plain),
            }),
            "DAY" or "WEEK" => Words(sub == "Num" ? ((int)now.DayOfWeek).ToString(Plain) : now.ToString("ddd", English)),
            "APM" => Words(now.ToString("tt", English)),
            "CPUMODEL" => Words(r.CpuName),
            "GPUMODEL" => Words(r.GpuName),
            "CPULOAD" => Number(r.CpuLoad),
            "GPULOAD" => Number(r.GpuLoad),
            "RAMLOAD" => Number(r.RamLoad),
            "GPURAMLOAD" => Number(r.GpuMemoryUsedMb / r.GpuMemoryTotalMb * 100),
            "DRVLOAD" or "HDDUSED" => Number(drive?.Percent),
            "CPUTEMP" => Temperature(r.CpuTemperature, fahrenheit),
            "GPUTEMP" => Temperature(r.GpuTemperature, fahrenheit),
            "CPUPWR" => Number(r.CpuPower),
            "GPUPWR" => Number(r.GpuPower),
            "CPUVOLTAGE" => Number(r.CpuVoltage, 100, "F1"),
            "GPUVOLTAGE" => Number(r.GpuVoltage, 100, "F1"),
            "CPUCLOCK" => Number(r.CpuClock, r.CpuClockMax),
            "GPUCLOCK" => Number(r.GpuClock, r.GpuClockMax),
            "CPUCLOCK_G" => Number(r.CpuClock / 1000, r.CpuClockMax / 1000, "F1"),
            "GPUCLOCK_G" => Number(r.GpuClock / 1000, r.GpuClockMax / 1000, "F1"),
            "CPUFAN" => Number(r.CpuFan, 3000),
            "GPUFAN" => Number(r.GpuFan, 3000),
            "PUMP" or "WATERPUMP" => Number(r.Pump, 3200),
            "RAM" => Number(r.RamUsedGb * 1024, r.RamTotalGb * 1024),
            "RAM_GB" => Number(r.RamUsedGb, r.RamTotalGb, "F1"),
            "RAMVALID" => Number(free * 1024, r.RamTotalGb * 1024),
            "RAMVALID_GB" => Number(free, r.RamTotalGb),
            "RAMTOTAL" => Number(r.RamTotalGb * 1024, r.RamTotalGb * 1024),
            "RAMTOTAL_GB" => Number(r.RamTotalGb, r.RamTotalGb),
            "GPURAM" => Number(r.GpuMemoryUsedMb, r.GpuMemoryTotalMb),
            "GPURAMTOTAL" => Number(r.GpuMemoryTotalMb, r.GpuMemoryTotalMb),
            "DOWNDSPEED" => Number(r.DownloadBytes / 1024),
            "UPSPEED" => Number(r.UploadBytes / 1024),
            _ => new(Missing, 0, 0, false), // FPS, water and disk temperature are not read yet
        };
    }

    private static ThemeValue Words(string text) => new(text, 0, 0, true);

    private static ThemeValue Number(double? value, double? max = 100, string format = "F0") =>
        value is not { } v || !double.IsFinite(v) ? new(Missing, 0, 0, false) : new(v.ToString(format, Plain), v, max > 0 ? Math.Clamp(v / max.Value, 0, 1) : 0, true);

    private static ThemeValue Temperature(double? celsius, bool fahrenheit) => fahrenheit ? Number(celsius * 9 / 5 + 32, 230) : Number(celsius, 110);

    /// <summary>The drive is named by letter ("C") or by position ("1").</summary>
    private static DriveStatus? Drive(Reading r, string sub) =>
        int.TryParse(sub, out var index) ? r.Drives.ElementAtOrDefault(index) : r.Drives.FirstOrDefault(d => sub.Length > 0 && d.Name.StartsWith(sub[..1], StringComparison.OrdinalIgnoreCase)) ?? r.Drives.FirstOrDefault();
}
