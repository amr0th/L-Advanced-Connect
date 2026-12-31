using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LAdvancedConnect.Controls;
using LAdvancedConnect.Core;

namespace LAdvancedConnect.Pages;

public partial class WirelessPage : UserControl
{
    private const string Untouched = "Do not control";
    private readonly Dictionary<string, (Border Card, TextBlock Title, TextBlock Detail, FanStrip Speeds)> cards = [];

    public WirelessPage()
    {
        InitializeComponent();
        state.Text = "Close L-Connect 3 and its services before using L-Wireless. Connecting only reads; fans change once you choose a profile.";
        Loaded += (_, _) => { SetOpen(false); SetOpen(App.Wireless.IsOpen); /* new cards: the Fan Profiles page also changes the choices */ if (App.Wireless.IsOpen) ShowDevices(); };
        App.Wireless.Updated += () => Dispatcher.BeginInvoke(ShowDevices);
        App.Wireless.Failed += message => Dispatcher.BeginInvoke(() => { SetOpen(false); state.Text = message; });
    }

    private void SetOpen(bool value)
    {
        open.IsEnabled = !value;
        close.IsEnabled = value;
        if (!value) { list.Children.Clear(); cards.Clear(); }
    }

    private async void OpenClicked(object sender, RoutedEventArgs e)
    {
        open.IsEnabled = false;
        state.Text = "Connecting…";
        try { await App.Wireless.OpenAsync(); SetOpen(true); state.Text = "Connected. Looking for devices…"; }
        catch (IOException error) { SetOpen(false); state.Text = error.Message; }
    }

    private async void CloseClicked(object sender, RoutedEventArgs e)
    {
        close.IsEnabled = false;
        await App.Wireless.CloseAsync();
        SetOpen(false);
        state.Text = "Disconnected. You can open L-Connect 3 again.";
    }

    private void ShowDevices()
    {
        if (!App.Wireless.IsOpen) return;
        if (open.IsEnabled) SetOpen(true);
        Show(App.Wireless.Devices);
    }

    private void Show(IReadOnlyList<WirelessDevice> devices)
    {
        state.Text = devices.Count == 0 ? "Connected, but no devices were found." : $"Connected. {devices.Count} devices.";
        foreach (var gone in cards.Keys.Except(devices.Select(d => d.Mac)).ToList()) { list.Children.Remove(cards[gone].Card); cards.Remove(gone); }
        foreach (var device in devices)
        {
            if (!cards.TryGetValue(device.Mac, out var card)) cards[device.Mac] = card = Create(device);
            card.Title.Text = device.FanCount > 0 ? $"{device.Model} × {device.FanCount}" : device.Model;
            card.Detail.Text = device.FanCount > 0
                ? $"{device.Pwm[0] / 2.55:F0}%" + (App.Wireless.Target(device.Mac) is { } target ? $"   ·   profile asks {target:F0}%" : "")
                : "No fans";
            if (App.Wireless.PumpTarget(device.Mac) is { } pump) card.Detail.Text += $"   ·   pump asked for {pump.Rpm} RPM" + (pump.IsFallback ? " (no CPU temperature)" : "");
            var speeds = device.Rpm.Take(Math.Min(device.FanCount, device.IsPump ? 3 : 4)).Select(r => ("", (double?)r));
            card.Speeds.Set([.. device.IsPump ? speeds.Append(("Pump", device.PumpRpm)) : speeds]);
        }
    }

    /// <summary>Made-up devices, for "--shot". Returns the first list of profiles.</summary>
    public ComboBox ShowSample()
    {
        Show([new("sample1", "", 1, 1, 0, 3, [0, 0, 0, 0], [980, 1010, 995, 0], [102, 102, 102, 0], 0, 1), new("sample2", "", 1, 2, 10, 3, [0, 0, 0, 0], [900, 910, 905, 2100], [102, 102, 102, 0], 0, 1)]);
        return cards["sample1"].Card.Child is DockPanel row ? row.Children.OfType<StackPanel>().First().Children.OfType<ComboBox>().First() : throw new InvalidOperationException();
    }

    private (Border, TextBlock, TextBlock, FanStrip) Create(WirelessDevice device)
    {
        var title = new TextBlock { Style = (Style)FindResource("Heading") };
        var detail = new TextBlock { Margin = new Thickness(0, 6, 0, 0), Foreground = (Brush)FindResource("Cerulean") };
        var row = new DockPanel();
        var choices = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(choices, Dock.Right);
        row.Children.Add(choices);
        void Choice(string? label, string? chosen, Action<string?> assign)
        {
            if (label is not null) choices.Children.Add(new TextBlock { Text = label, Style = (Style)FindResource("Hint"), Margin = new Thickness(0, choices.Children.Count > 0 ? 10 : 0, 0, 4) });
            var profile = new ComboBox { Width = 180, ItemsSource = Settings.Current.FanProfiles.Select(p => p.Name).Prepend(Untouched).ToList() };
            profile.SelectedItem = chosen ?? Untouched;
            profile.SelectionChanged += (_, _) =>
            {
                if (profile.SelectedItem is not string name) return;
                assign(name == Untouched ? null : name);
                Settings.Current.Save();
            };
            choices.Children.Add(profile);
        }
        if (device.HasFans) Choice(device.IsPump ? "Radiator fans" : null, Settings.Current.WirelessProfiles.GetValueOrDefault(device.Mac), name => Settings.Current.Assign([device.Mac], name));
        if (device.IsPump) Choice("Pump", Settings.Current.PumpProfiles.GetValueOrDefault(device.Mac), name => Settings.Current.AssignPump(device.Mac, name));
        var speeds = new FanStrip { Margin = new Thickness(0, 10, 0, 0) };
        var info = new StackPanel { Children = { title, speeds, detail } };
        if (device.IsPump) info.Children.Add(new TextBlock { Text = $"Radiator fans run from {device.MinimumPercent}% up. For the pump, 0% to 100% is {PumpProtocol.MinimumRpm} to {PumpProtocol.MaximumRpm(device)} RPM.", Style = (Style)FindResource("Hint"), Margin = new Thickness(0, 6, 0, 0) });
        row.Children.Add(info);
        var card = new Border { Style = (Style)FindResource("CardBox"), Margin = new Thickness(0, 0, 8, 12), Child = row };
        list.Children.Add(card);
        return (card, title, detail, speeds);
    }
}
