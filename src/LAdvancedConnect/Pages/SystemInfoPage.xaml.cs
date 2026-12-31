using System.Windows;
using System.Windows.Controls;
using LAdvancedConnect.Controls;
using LAdvancedConnect.Core;

namespace LAdvancedConnect.Pages;

public partial class SystemInfoPage : UserControl
{
    private string shownSpecs = "";

    public SystemInfoPage()
    {
        InitializeComponent();
        if (Administrator.IsActive) unlock.Visibility = Visibility.Collapsed;
        Loaded += (_, _) => { Show(App.Status.Current); App.Status.Updated += OnUpdated; };
        Unloaded += (_, _) => App.Status.Updated -= OnUpdated;
    }

    private void UnlockClicked(object sender, RoutedEventArgs e)
    {
        SingleInstance.StopListening(); // or the new copy would only show this one
        if (!Administrator.OpenCopy()) { App.Listen(); return; }
        Settings.Current.RunAsAdministrator = true; // asks again at each start; can be turned off in the settings page
        Settings.Current.Save();
        App.CloseCompletely();
    }

    private void OnUpdated(Reading reading) => Dispatcher.BeginInvoke(() => Show(reading));

    private static string Unit(double? value, string format, string unit) => value is { } v ? v.ToString(format) + unit : "—";

    private readonly Dictionary<string, (StackPanel Box, TextBlock Name, TextBlock Level, FanStrip Speeds)> fanBoxes = [];

    /// <summary>Boxes are kept from one reading to the next, so that the fans turn without jumps.</summary>
    private void ShowFans(Reading r)
    {
        List<(string Key, string Name, string Level, List<(string, double?)> Speeds)> rows =
        [
            .. r.WirelessFans.Select(d => (d.Mac, d.IsPump ? $"HydroShift II radiator × {d.FanCount}" : $"{d.Model} × {d.FanCount}", $"{d.Pwm[0] / 2.55:F0}%", d.Rpm.Take(Math.Min(d.FanCount, d.IsPump ? 3 : 4)).Select(x => ("", (double?)x)).ToList())),
            .. r.BoardFans.Select(f => ("board " + f.Name, "Motherboard: " + f.Name, "", new List<(string, double?)> { ("", f.Rpm) })),
        ];
        foreach (var gone in fanBoxes.Keys.Except(rows.Select(x => x.Key)).ToList()) { fans.Children.Remove(fanBoxes[gone].Box); fanBoxes.Remove(gone); }
        foreach (var row in rows)
        {
            if (!fanBoxes.TryGetValue(row.Key, out var box))
            {
                var name = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, Foreground = (System.Windows.Media.Brush)FindResource("Muted") };
                var level = new TextBlock { Style = (Style)FindResource("Hint") };
                DockPanel.SetDock(level, Dock.Right);
                var speeds = new FanStrip { Margin = new Thickness(0, 6, 0, 0) };
                fanBoxes[row.Key] = box = (new StackPanel { Margin = new Thickness(0, 0, 24, 14), Children = { new DockPanel { Children = { level, name } }, speeds } }, name, level, speeds);
                fans.Children.Add(box.Box);
            }
            (box.Name.Text, box.Level.Text) = (row.Name, row.Level);
            box.Speeds.Set(row.Speeds);
        }
        fansCard.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Made-up fans, for "--shot".</summary>
    public void ShowSample() => Show(App.Status.Current with { WirelessFans = [new("a", "", 8, 1, 10, 3, [0, 0, 0, 0], [900, 910, 905, 2100], [102, 102, 102, 0], 0, 1), new("b", "", 8, 2, 0, 3, [41, 41, 41, 0], [1245, 1246, 1250, 0], [152, 152, 152, 0], 0, 1), new("c", "", 8, 3, 0, 1, [41, 0, 0, 0], [1245, 0, 0, 0], [152, 0, 0, 0], 0, 1)] });

    private void Show(Reading r)
    {
        var settings = Settings.Current;
        cpuRing.Value = r.CpuLoad; gpuRing.Value = r.GpuLoad; ramRing.Value = r.RamLoad;
        cpuTempBar.Value = r.CpuTemperature ?? 0; cpuTemp.Text = settings.Temperature(r.CpuTemperature);
        gpuTempBar.Value = r.GpuTemperature ?? 0; gpuTemp.Text = settings.Temperature(r.GpuTemperature);
        cpuClockBar.Value = r.CpuClock ?? 0; cpuClock.Text = Unit(r.CpuClock, "F0", " MHz");
        gpuClockBar.Value = r.GpuClock ?? 0; gpuClock.Text = Unit(r.GpuClock, "F0", " MHz");
        cpuPower.Text = Unit(r.CpuPower, "F0", " W"); cpuVoltage.Text = Unit(r.CpuVoltage, "F2", " V");
        gpuPower.Text = Unit(r.GpuPower, "F0", " W"); gpuVoltage.Text = Unit(r.GpuVoltage, "F2", " V");
        ramText.Text = r.RamTotalGb is { } total ? $"{r.RamUsedGb:F1} / {total:F0} GB" : "—";
        netDown.Text = ScreenArt.Rate(r.DownloadBytes); netUp.Text = ScreenArt.Rate(r.UploadBytes);
        cpuName.Text = r.CpuName; gpuName.Text = r.GpuName;
        fanCpu.Rpm = r.CpuFan; fanGpu.Rpm = r.GpuFan; fanPump.Rpm = r.Pump;
        ShowFans(r);
        drives.ItemsSource = r.Drives;

        (string, string)[] rows = [("CPU", r.CpuName), ("GPU", r.GpuName), ("Memory", Unit(r.RamTotalGb, "F0", " GB")), ("Motherboard", r.Motherboard is "" ? "—" : r.Motherboard),
            ("Storage", string.Join("   ", r.Drives.Select(d => $"{d.Name} {d.TotalGb:F0} GB"))), ("Windows", Environment.OSVersion.Version.ToString())];
        var key = string.Join("|", rows.Select(x => x.Item2).Concat(r.BoardFans.Select(f => f.Name)));
        if (key == shownSpecs) return;
        shownSpecs = key;
        specs.Children.Clear();
        foreach (var (name, value) in rows) AddSpec(name, value);
        if (r.BoardFans.Count > 0) AddSpec("Motherboard fans", string.Join("   ", r.BoardFans.Select(f => f.Name)));
        AddSpec("Lian Li devices", string.Join("\n", Devices.Scan().Select(d => $"{d.Name}  ({d.UsbId})")) is { Length: > 0 } found ? found : "None");
    }

    private void AddSpec(string name, string value)
    {
        var label = new TextBlock { Text = name, Width = 180, Foreground = (System.Windows.Media.Brush)FindResource("Muted") };
        DockPanel.SetDock(label, Dock.Left);
        specs.Children.Add(new DockPanel { Margin = new Thickness(0, 8, 0, 8), Children = { label, new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, LineHeight = 24 } } });
    }
}
