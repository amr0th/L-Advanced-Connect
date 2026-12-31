using System.Windows;
using System.Windows.Controls;
using LAdvancedConnect.Core;

namespace LAdvancedConnect.Pages;

public partial class FanProfilePage : UserControl
{
    private static List<FanProfile> Profiles => Settings.Current.FanProfiles;
    private int selected;

    public FanProfilePage()
    {
        InitializeComponent();
        for (var i = 0; i < Profiles.Count; i++)
        {
            var index = i;
            var button = new RadioButton { Content = Profiles[i].Name, GroupName = "profile", Margin = new Thickness(0, 0, 0, 8), };
            button.Checked += (_, _) => Select(index);
            profiles.Children.Add(button);
        }
        chart.Edited += () => { Settings.Current.Save(); Refresh(); };
        Loaded += (_, _) => { ShowProfileInUse(); App.Status.Updated += OnUpdated; };
        Unloaded += (_, _) => App.Status.Updated -= OnUpdated;
    }

    /// <summary>The page opens at the profile that most fans use.</summary>
    private void ShowProfileInUse()
    {
        var used = Settings.Current.WirelessProfiles.Values.GroupBy(name => name).OrderByDescending(g => g.Count()).Select(g => Profiles.FindIndex(p => p.Name == g.Key)).FirstOrDefault(i => i >= 0, selected);
        if (used < profiles.Children.Count) ((RadioButton)profiles.Children[used]).IsChecked = true;
        Select(used); // also when it was selected already
    }

    private void OnUpdated(Reading _) => Dispatcher.BeginInvoke(Refresh);

    private void Select(int index)
    {
        if (index >= Profiles.Count) return;
        selected = index;
        chart.Profile = Profiles[index];
        fixedSpeed.IsChecked = Profiles[index].Fixed;
        Refresh();
    }

    private void ApplyClicked(object sender, RoutedEventArgs e)
    {
        Settings.Current.Assign(App.Wireless.OwnFans.Select(d => d.Mac), Profiles[selected].Name);
        Settings.Current.Save();
        Refresh();
    }

    private void ShowUse(string profile)
    {
        var own = App.Wireless.OwnFans;
        var users = own.Where(d => Settings.Current.WirelessProfiles.GetValueOrDefault(d.Mac) == profile).ToList();
        apply.IsEnabled = users.Count < own.Count;
        var pumps = App.Wireless.Devices.Count(d => d.IsPump && Settings.Current.PumpProfiles.GetValueOrDefault(d.Mac) == profile);
        usedBy.Text = own.Count == 0 ? "No wireless fans are connected."
            : users.Count == 0 ? (pumps > 0 ? "" : "Not in use.")
            : users.Count == own.Count ? "In use by all fans."
            : "In use by:\n" + string.Join("\n", users.Select(d => d.IsPump ? $"HydroShift II radiator × {d.FanCount}" : $"{d.Model} × {d.FanCount}"));
        if (pumps > 0) usedBy.Text = (usedBy.Text + "\nIn use by the pump.").Trim();
    }

    private void Refresh()
    {
        if (chart.Profile is not { } profile) return;
        ShowUse(profile.Name);
        // Without access to the CPU sensor the GPU still gives a live marker.
        var r = App.Status.Current;
        var (source, value) = r.CpuTemperature is { } cpu ? ("CPU", cpu) : ("GPU", r.GpuTemperature);
        chart.Temperature = value;
        now.Text = value is { } t ? $"{source} {Settings.Current.Temperature(t)} → {profile.SpeedAt(t):F0}%" : "No temperature reading";
    }

    private void FixedClicked(object sender, RoutedEventArgs e)
    {
        var profile = Profiles[selected];
        profile.Fixed = fixedSpeed.IsChecked == true;
        if (!profile.Fixed && profile.Points.Count == 0) profile.Points = FanProfile.Defaults()[1].Points;
        Settings.Current.Save();
        Select(selected);
    }

    private void Reset(object sender, RoutedEventArgs e)
    {
        var defaults = FanProfile.Defaults();
        if (selected >= defaults.Count) return;
        Profiles[selected] = defaults[selected];
        Settings.Current.Save();
        Select(selected);
    }
}
