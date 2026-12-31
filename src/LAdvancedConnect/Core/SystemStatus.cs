using LibreHardwareMonitor.Hardware;

namespace LAdvancedConnect.Core;

public sealed record DriveStatus(string Name, double UsedGb, double TotalGb)
{
    public double Percent => TotalGb > 0 ? UsedGb / TotalGb * 100 : 0;
}

/// <summary>One reading. Null means the PC does not report that value to this program.</summary>
public sealed record Reading
{
    public string CpuName { get; init; } = "CPU";
    public string GpuName { get; init; } = "GPU";
    public string Motherboard { get; init; } = "";
    public double? CpuLoad { get; init; }
    public double? CpuTemperature { get; init; }
    public double? CpuClock { get; init; }
    public double? CpuPower { get; init; }
    public double? CpuVoltage { get; init; }
    public double? GpuLoad { get; init; }
    public double? GpuTemperature { get; init; }
    public double? GpuClock { get; init; }
    public double? GpuPower { get; init; }
    public double? GpuVoltage { get; init; }
    public double? GpuFan { get; init; }
    public double? GpuMemoryUsedMb { get; init; }
    public double? GpuMemoryTotalMb { get; init; }
    public double? CpuFan { get; init; }
    public double? Pump { get; init; }
    /// <summary>When it was read, in <see cref="Environment.TickCount64"/>.</summary>
    public long At { get; init; } = Environment.TickCount64;
    public IReadOnlyList<WirelessDevice> WirelessFans { get; init; } = [];
    /// <summary>Fans connected to the motherboard that are turning.</summary>
    public IReadOnlyList<(string Name, double Rpm)> BoardFans { get; init; } = [];
    /// <summary>Highest clocks seen, for bars that need a full scale.</summary>
    public double CpuClockMax { get; init; } = 5000;
    public double GpuClockMax { get; init; } = 3000;
    public double? RamLoad { get; init; }
    public double? RamUsedGb { get; init; }
    public double? RamTotalGb { get; init; }
    public double DownloadBytes { get; init; }
    public double UploadBytes { get; init; }
    public IReadOnlyList<DriveStatus> Drives { get; init; } = [];
}

public sealed class SystemStatus : IDisposable
{
    private readonly Computer computer = new()
    {
        IsCpuEnabled = true, IsGpuEnabled = true, IsMemoryEnabled = true, IsMotherboardEnabled = true, IsNetworkEnabled = true,
    };
    private readonly CancellationTokenSource stop = new();
    private Task loop = Task.CompletedTask;

    public Reading Current { get; private set; } = new();
    /// <summary>False only until the first reading, a second or two after the start.</summary>
    public volatile bool HasRead;
    /// <summary>The wireless devices last seen: the pump of the water cooler is one of them.</summary>
    public Func<IReadOnlyList<WirelessDevice>>? WirelessDevices { get; set; }
    /// <summary>Raised on a worker thread, once a second.</summary>
    public event Action<Reading>? Updated;

    public void Start() => loop = Task.Run(async () =>
    {
        computer.Open();
        while (!stop.IsCancellationRequested)
        {
            Current = Read();
            HasRead = true;
            Updated?.Invoke(Current);
            try { await Task.Delay(1000, stop.Token); } catch (OperationCanceledException) { }
        }
        computer.Close();
    });

    private double cpuClockMax = 5000, gpuClockMax = 3000;

    private Reading Read()
    {
        foreach (var hardware in computer.Hardware)
        {
            hardware.Update();
            foreach (var sub in hardware.SubHardware) sub.Update();
        }
        var cpu = computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Cpu);
        // Prefer a discrete card over graphics built into the processor.
        var gpu = computer.Hardware.Where(h => h.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel)
            .OrderBy(h => h.HardwareType == HardwareType.GpuNvidia ? 0 : 1)
            .ThenByDescending(h => Pick(h, SensorType.SmallData, "GPU Memory Total") ?? 0).FirstOrDefault();
        var board = computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Motherboard);
        var (used, total) = Memory();
        var network = computer.Hardware.Where(h => h.HardwareType == HardwareType.Network).SelectMany(h => h.Sensors)
            .Where(s => s.SensorType == SensorType.Throughput).ToList();

        // Without driver access the voltage register reads as zero, which decodes to a false 1.55 V.
        var cpuTemperature = Positive(Pick(cpu, SensorType.Temperature, "Package", "Tctl", "Average"));

        var cpuClock = Positive(cpu?.Sensors.Where(s => s.SensorType == SensorType.Clock && s.Name.Contains("Core")).Max(s => s.Value));
        var gpuClock = Positive(Pick(gpu, SensorType.Clock, "GPU Core"));
        cpuClockMax = Math.Max(cpuClockMax, cpuClock ?? 0);
        gpuClockMax = Math.Max(gpuClockMax, gpuClock ?? 0);

        var fans = (board?.SubHardware ?? []).SelectMany(h => h.Sensors).Where(s => s.SensorType == SensorType.Fan && s.Value > 0).Select(s => (s.Name, Rpm: (double)s.Value!)).ToList();
        double? Fan(string name) => fans.Where(f => f.Name.Contains(name, StringComparison.OrdinalIgnoreCase)).Select(f => (double?)f.Rpm).FirstOrDefault();
        var wireless = WirelessDevices?.Invoke() ?? [];
        var cooler = wireless.FirstOrDefault(d => d.IsPump);

        return new Reading
        {
            BoardFans = fans,
            WirelessFans = [.. wireless.Where(d => d.HasFans)],
            CpuFan = cooler is { FanCount: > 0 } ? cooler.Rpm[0] : Fan("CPU"),
            Pump = cooler is not null ? cooler.PumpRpm : Fan("Pump"),
            CpuClockMax = cpuClockMax,
            GpuClockMax = gpuClockMax,
            GpuFan = Pick(gpu, SensorType.Fan, "GPU"),
            GpuMemoryUsedMb = Pick(gpu, SensorType.SmallData, "GPU Memory Used"),
            GpuMemoryTotalMb = Pick(gpu, SensorType.SmallData, "GPU Memory Total"),
            CpuName = cpu?.Name ?? "CPU",
            GpuName = gpu?.Name ?? "GPU",
            Motherboard = board?.Name ?? "",
            CpuLoad = Pick(cpu, SensorType.Load, "CPU Total"),
            CpuTemperature = cpuTemperature,
            CpuClock = cpuClock,
            CpuPower = Positive(Pick(cpu, SensorType.Power, "Package")),
            CpuVoltage = cpuTemperature is null ? null : Positive(Pick(cpu, SensorType.Voltage, "Core")),
            GpuLoad = Pick(gpu, SensorType.Load, "GPU Core"),
            GpuTemperature = Positive(Pick(gpu, SensorType.Temperature, "GPU Core")),
            GpuClock = gpuClock,
            GpuPower = Positive(Pick(gpu, SensorType.Power, "Package", "GPU")),
            GpuVoltage = Positive(Pick(gpu, SensorType.Voltage, "GPU Core")),
            RamLoad = total > 0 ? used / total * 100 : null,
            RamUsedGb = used,
            RamTotalGb = total,
            DownloadBytes = network.Where(s => s.Name.Contains("Download")).Sum(s => s.Value ?? 0),
            UploadBytes = network.Where(s => s.Name.Contains("Upload")).Sum(s => s.Value ?? 0),
            Drives = [.. DriveInfo.GetDrives().Where(d => d is { DriveType: DriveType.Fixed, IsReady: true })
                .Select(d => new DriveStatus(d.Name.TrimEnd('\\'), Gb(d.TotalSize - d.TotalFreeSpace), Gb(d.TotalSize)))],
        };
    }

    private static double Gb(double bytes) => bytes / (1L << 30);
    private static double? Positive(double? value) => value > 0 ? value : null;

    private static double? Pick(IHardware? hardware, SensorType type, params string[] names)
    {
        var sensors = hardware?.Sensors.Where(s => s.SensorType == type && s.Value.HasValue).ToList() ?? [];
        return names.Select(n => sensors.FirstOrDefault(s => s.Name.Contains(n))).FirstOrDefault(s => s is not null)?.Value;
    }

    private static (double Used, double Total) Memory()
    {
        var status = new MemoryStatus { Length = 64 };
        return GlobalMemoryStatusEx(ref status) ? (Gb(status.Total - status.Available), Gb(status.Total)) : (0, 0);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong Total, Available, PageTotal, PageAvailable, VirtualTotal, VirtualAvailable, Extended;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    public void Dispose()
    {
        stop.Cancel();
        loop.Wait(2000);
    }
}
