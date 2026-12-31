namespace LAdvancedConnect.Core;

/// <summary>Decides when the emergency lights are on. It needs a few hot seconds to start, and a cooler while to end, so it does not flicker.</summary>
public sealed class HeatAlarm
{
    /// <summary>Blue and red. The speed gives about two flashes a second; three or more can harm people with photosensitive epilepsy.</summary>
    public static readonly LightLook Look = new(LightEffect.Warning, [0x0020FF, 0xFF0000], 90);
    public const int CoolerBy = 5;
    private static readonly TimeSpan HotFor = TimeSpan.FromSeconds(3), CoolFor = TimeSpan.FromSeconds(10);
    private readonly object gate = new();
    private DateTime? hotSince, coolSince;
    private DateTime testUntil;
    private bool overheated;

    public bool IsActive { get; private set; }
    /// <summary>What is too hot, for the message on the window.</summary>
    public string Reason { get; private set; } = "";
    /// <summary>Raised when the alarm starts or ends, on the thread that updated it.</summary>
    public event Action<bool>? Changed;

    /// <summary>Shows the alarm for a moment, whatever the temperature.</summary>
    public void Test(DateTime now, int seconds = 10) { lock (gate) testUntil = now.AddSeconds(seconds); }

    public void Update(Settings settings, Reading reading, DateTime now)
    {
        bool changed;
        lock (gate)
        {
            bool cpu = reading.CpuTemperature >= settings.EmergencyCpu, gpu = reading.GpuTemperature >= settings.EmergencyGpu;
            var cool = !(reading.CpuTemperature > settings.EmergencyCpu - CoolerBy) && !(reading.GpuTemperature > settings.EmergencyGpu - CoolerBy);
            hotSince = cpu || gpu ? hotSince ?? now : null;
            coolSince = cool ? coolSince ?? now : null;
            if (!settings.EmergencyMode) overheated = false;
            else if (now - hotSince >= HotFor) overheated = true;
            else if (now - coolSince >= CoolFor) overheated = false;

            var hot = new List<string>();
            if (cpu) hot.Add("CPU " + settings.Temperature(reading.CpuTemperature));
            if (gpu) hot.Add("GPU " + settings.Temperature(reading.GpuTemperature));
            Reason = !overheated ? "Emergency lights test" : hot.Count > 0 ? "Overheating: " + string.Join(", ", hot) : "Cooling down";
            var active = overheated || now < testUntil;
            changed = active != IsActive;
            IsActive = active;
        }
        if (changed) Changed?.Invoke(IsActive);
    }
}
