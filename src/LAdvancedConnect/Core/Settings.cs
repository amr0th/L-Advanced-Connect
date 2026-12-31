using System.Text.Json.Serialization;
using System.Text.Json;
using Microsoft.Win32;

namespace LAdvancedConnect.Core;

public sealed class FanProfile
{
    public string Name { get; set; } = "";
    public bool Fixed { get; set; }
    public int FixedPercent { get; set; } = 50;
    /// <summary>Temperature (°C) and speed (%), sorted by temperature.</summary>
    public List<double[]> Points { get; set; } = [];

    public double SpeedAt(double temperature)
    {
        if (Fixed || Points.Count == 0) return FixedPercent;
        if (temperature <= Points[0][0]) return Points[0][1];
        for (var i = 1; i < Points.Count; i++)
        {
            double[] a = Points[i - 1], b = Points[i];
            if (temperature <= b[0]) return b[0] == a[0] ? b[1] : a[1] + (b[1] - a[1]) * (temperature - a[0]) / (b[0] - a[0]);
        }
        return Points[^1][1];
    }

    public static List<FanProfile> Defaults() =>
    [
        new() { Name = "Quiet", Points = [[0, 25], [35, 25], [55, 40], [75, 65], [90, 100]] },
        new() { Name = "Standard", Points = [[0, 35], [35, 40], [55, 55], [75, 80], [90, 100]] },
        new() { Name = "High Speed", Points = [[0, 50], [35, 60], [55, 75], [75, 95], [90, 100]] },
        new() { Name = "Full Speed", Fixed = true, FixedPercent = 100 },
    ];
}

public sealed class Settings
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "L-Advanced-Connect", OldRunName = "LConnectClone";
    private static readonly string FilePath = Path.Combine(AppFolder.Path, "settings.json");

    private static readonly Lazy<Settings> Loaded = new(Load); // not before AppFolder.TakeOver
    public static Settings Current => Loaded.Value;

    public bool Fahrenheit { get; set; }
    public bool RunAsAdministrator { get; set; } = true;
    /// <summary>Closing the window leaves the program running next to the clock. Off until the user turns it on.</summary>
    public bool KeepInTray { get; set; }
    /// <summary>Every start leaves the window out of the way: in the tray with <see cref="KeepInTray"/>, or else on the taskbar.</summary>
    public bool StartMinimized { get; set; }
    /// <summary>Blue and red lights when the processor or the graphics card is too hot. Off until the user turns it on. Limits in °C.</summary>
    public bool EmergencyMode { get; set; }
    public int EmergencyCpu { get; set; } = 90;
    public int EmergencyGpu { get; set; } = 85;
    /// <summary>Offer to download ffmpeg at each start while it is missing.</summary>
    public bool AskForFFmpeg { get; set; } = true;
    /// <summary>Keep log.txt, and the log of OpenRGB from its next start.</summary>
    public bool LogOn { get; set; } = true;
    /// <summary>Largest size of log.txt.</summary>
    public int LogKilobytes { get; set; } = 256;
    /// <summary>Most lines written in ten minutes.</summary>
    public int LogLines { get; set; } = 30;
    public ScreenOptions UniversalScreen { get; set; } = new();
    public ScreenOptions HydroShift { get; set; } = new();
    // Names used by the first version. They are read, and not written again.
    public int ScreenBrightness { set => UniversalScreen.Brightness = value; }
    public bool ScreenRotated180 { set => UniversalScreen.Turn = value ? 180 : 0; }
    public string? ScreenImage { set => UniversalScreen.Image = value; }
    public string? ScreenTheme { set => UniversalScreen.Theme = value; }
    public LightEffect LightEffect { get; set; } = LightEffect.Rainbow;
    public List<uint> LightColors { get; set; } = [0x17BEFF, 0xFF0040, 0x00FF3C, 0xFFD500];
    public bool LightReverse { get; set; }
    /// <summary>The effect was on when the program closed, so it returns at the next start.</summary>
    public bool LightsOn { get; set; }
    /// <summary>Lights on each header of the motherboard, by "device|header".</summary>
    public Dictionary<string, int> LightZones { get; set; } = [];
    [JsonIgnore] public LightLook LightLook => new(LightEffect, [.. LightColors], LightSpeed, LightBrightness, LightReverse);
    public int LightSpeed { get; set; } = 50;
    public int LightBrightness { get; set; } = 100;
    /// <summary>Devices the user switched on or off, by name or address.</summary>
    public Dictionary<string, bool> LightDevices { get; set; } = [];
    public bool IncludesLight(LightDevice device) =>
        LightDevices.TryGetValue(device.Key, out var chosen) ? chosen : device.Kind is LightKind.Memory or LightKind.Keyboard or LightKind.Mouse or LightKind.Screen or LightKind.Wireless;
    /// <summary>Fan profile of each wireless device, by address. Without one, its fans are left alone.</summary>
    public Dictionary<string, string> WirelessProfiles { get; set; } = [];
    /// <summary>Gives a profile to these devices, or takes it away with null. The dictionary is replaced whole: another thread reads it.</summary>
    public void Assign(IEnumerable<string> macs, string? profile)
    {
        var chosen = macs.ToHashSet();
        WirelessProfiles = new(WirelessProfiles.Where(p => !chosen.Contains(p.Key)).Concat(profile is null ? [] : chosen.Select(m => KeyValuePair.Create(m, profile))));
    }

    /// <summary>Profile of each pump, by address. Without one, the pump is left alone.</summary>
    public Dictionary<string, string> PumpProfiles { get; set; } = [];
    public void AssignPump(string mac, string? profile) =>
        PumpProfiles = new(PumpProfiles.Where(p => p.Key != mac).Concat(profile is null ? [] : [KeyValuePair.Create(mac, profile)]));

    public List<FanProfile> FanProfiles { get; set; } = FanProfile.Defaults();

    /// <summary>The first version had the profile names in Portuguese.</summary>
    private static Dictionary<string, string> OldNames => new() { ["Silencioso"] = "Quiet", ["Normal"] = "Standard", ["R\u00E1pido"] = "High Speed", ["M\u00E1ximo"] = "Full Speed" };

    public static Settings Read(string json)
    {
        var settings = JsonSerializer.Deserialize<Settings>(json) ?? new();
        foreach (var profile in settings.FanProfiles) profile.Name = OldNames.GetValueOrDefault(profile.Name, profile.Name);
        foreach (var screen in new[] { settings.UniversalScreen, settings.HydroShift }) (screen.Image, screen.Theme) = (AppFolder.Moved(screen.Image), AppFolder.Moved(screen.Theme));
        settings.WirelessProfiles = settings.WirelessProfiles.ToDictionary(p => p.Key, p => OldNames.GetValueOrDefault(p.Value, p.Value));
        return settings;
    }

    private static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath)) return Read(File.ReadAllText(FilePath));
        }
        catch (Exception e) when (e is JsonException or IOException) { }
        return new();
    }

    /// <summary>For "--shot", which walks through the choices and must not keep them.</summary>
    public static bool IsFrozen { get; set; }

    public void Save()
    {
        if (IsFrozen) return;
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }

    public string Temperature(double? celsius) => celsius is not { } c ? "—" : Fahrenheit ? $"{c * 9 / 5 + 32:F0} °F" : $"{c:F0} °C";

    public static bool RunsAtLogon
    {
        get { using var key = Registry.CurrentUser.OpenSubKey(RunKey); return (key?.GetValue(RunName) ?? key?.GetValue(OldRunName)) is not null || LogonTask.Exists; }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            // A task opens the program with administrator rights and no question. Only an administrator can create or delete it.
            var task = value ? Administrator.IsActive && LogonTask.Create() : LogonTask.Exists && !LogonTask.Delete();
            if (value && !task) key.SetValue(RunName, $"\"{Environment.ProcessPath}\"");
            else key.DeleteValue(RunName, false);
            key.DeleteValue(OldRunName, false);
        }
    }

    /// <summary>The program file had another name until version 0.8.0, and Windows may still be told to open that one.</summary>
    public static void RepairLogon()
    {
        using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            if (key.GetValue(OldRunName) is not null)
            {
                key.SetValue(RunName, $"\"{Environment.ProcessPath}\"");
                key.DeleteValue(OldRunName, false);
            }
        if (Administrator.IsActive) LogonTask.Repair();
    }
}
