using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LAdvancedConnect.Core;

namespace LAdvancedConnect.Pages;

public partial class LightingPage : UserControl
{
    private static readonly (LightEffect Effect, string Name)[] Names =
    [
        (LightEffect.Fixed, "Static Color"), (LightEffect.Breathing, "Breathing"), (LightEffect.Rainbow, "Rainbow"), (LightEffect.Cycle, "Rainbow Morph"),
        (LightEffect.RainbowWave, "Rainbow Wave"), (LightEffect.ColorWave, "Wave"), (LightEffect.Paint, "Paint"), (LightEffect.Runway, "Runway"),
        (LightEffect.Tide, "Tide"), (LightEffect.BlowUp, "Blow Up"), (LightEffect.Meteor, "Meteor"), (LightEffect.MeteorRainbow, "Meteor Rainbow"),
        (LightEffect.MeteorShower, "Meteor Shower"), (LightEffect.Snooker, "Snooker"), (LightEffect.Mixing, "Mixing"), (LightEffect.PingPong, "Ping Pong"),
        (LightEffect.Stack, "Stack"), (LightEffect.Twinkle, "Twinkle"), (LightEffect.River, "River"), (LightEffect.Hourglass, "Hourglass"),
        (LightEffect.Electric, "Electric Current"), (LightEffect.Heartbeat, "Heartbeat"), (LightEffect.Scan, "Scan"), (LightEffect.Door, "Door"),
        (LightEffect.Disco, "Disco"), (LightEffect.Warning, "Warning"), (LightEffect.Collide, "Collide"), (LightEffect.Ripple, "Ripple"),
        (LightEffect.Taichi, "Taichi"), (LightEffect.Off, "Off"),
    ];
    private static readonly uint[] Colors = [0xFF0000, 0xFF7A00, 0xFFD500, 0x00FF3C, 0x17BEFF, 0x0040FF, 0xA020FF, 0xFFFFFF];
    private readonly DispatcherTimer delay = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer animation = new() { Interval = TimeSpan.FromMilliseconds(50) };
    /// <summary>On the stage while no device is known.</summary>
    private static readonly LightDevice Example = new(0, "Example", LightKind.Wireless, 72) { Mac = "", FanCount = 3 };
    private LightDevice onStage = Example;
    private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    private int slot;
    private string shownKeys = "";
    private static Settings Options => Settings.Current;

    public LightingPage()
    {
        InitializeComponent();
        foreach (var (effect, name) in Names)
        {
            var button = new RadioButton { Content = name, IsChecked = Options.LightEffect == effect, Margin = new Thickness(0, 0, 8, 8), FontSize = 13, Padding = new Thickness(4, 0, 4, 0) };
            button.Checked += (_, _) => { Options.LightEffect = effect; slot = 0; ShowColors(); Changed(); };
            effects.Children.Add(button);
        }
        foreach (var color in Colors)
        {
            var swatch = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = Brush(color), Cursor = Cursors.Hand };
            swatch.MouseLeftButtonUp += (_, _) => SetColor(color);
            swatches.Children.Add(swatch);
        }
        while (Options.LightColors.Count < 4) Options.LightColors.Add(0xFFFFFF);
        ShowColors();
        reverse.IsChecked = Options.LightReverse;
        speed.Value = Options.LightSpeed;
        brightness.Value = Options.LightBrightness;
        ShowValues();
        ShowDevices();
        SetPlaying(App.Lighting.IsPlaying);
        state.Text = "Looking for devices…";
        animation.Tick += (_, _) => DrawPreview();
        Loaded += (_, _) => { DrawPreview(); animation.Start(); };
        Unloaded += (_, _) => animation.Stop();
        delay.Tick += async (_, _) => { delay.Stop(); if (App.Lighting.IsPlaying) await PlayAsync(); };
        App.Lighting.DevicesChanged += () => Dispatcher.BeginInvoke(() => { ShowDevices(); SetPlaying(App.Lighting.IsPlaying); Summarize(); });
        App.Wireless.Updated += () => Dispatcher.BeginInvoke(() => { if (Keys() != shownKeys) ShowDevices(); });
        App.Lighting.Failed += message => Dispatcher.BeginInvoke(() => { SetPlaying(App.Lighting.IsPlaying); state.Text = message; });
        App.Wireless.LightFailed += message => Dispatcher.BeginInvoke(() => state.Text = message);
        if (App.Lighting.Devices.Count > 0) Summarize();
    }

    private static SolidColorBrush Brush(uint c) => new(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c));

    private void ShowDevices()
    {
        list.Children.Clear();
        shownKeys = Keys();
        foreach (var (title, isOpenRgb) in new[] { ("Lian Li", false), ("OpenRGB", true) })
        {
            var devices = App.Lighting.Devices.Where(d => d.IsOpenRgb == isOpenRgb).ToList();
            list.Children.Add(new TextBlock { Text = title, Foreground = (Brush)FindResource("Cerulean"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) });
            foreach (var device in devices) AddDevice(device);
            if (devices.Count == 0) list.Children.Add(new TextBlock { Text = "None", Style = (Style)FindResource("Hint"), Margin = new Thickness(0, 0, 0, 20) });
        }
        ShowStage(App.Lighting.Devices);
        memory.Visibility = App.Lighting.Devices.Any(d => d.Kind == LightKind.Memory) ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string Keys() => string.Join("|", App.Lighting.Devices.Select(d => $"{d.Key} {d.LedCount}"));

    private void AddDevice(LightDevice device)
    {
        var name = new StackPanel { Width = 146, Children =
        {
            new TextBlock { Text = device.Name, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = device.Name },
            new TextBlock { Text = $"{device.LedCount} LEDs", Style = (Style)FindResource("Hint") },
        } };
        var box = new CheckBox { Content = name, IsChecked = Options.IncludesLight(device), IsEnabled = device.LedCount > 0, Margin = new Thickness(0, 0, 0, 16) };
        box.Click += (_, _) => { Options.LightDevices[device.Key] = box.IsChecked == true; Changed(); };
        list.Children.Add(box);
        // Strips on the motherboard cannot say how many lights they have.
        foreach (var zone in device.Zones)
        {
            var count = new TextBox { Text = zone.LedCount.ToString(), Width = 60, ToolTip = $"Number of LEDs connected here, up to {zone.Maximum}" };
            async Task Resize()
            {
                if (!int.TryParse(count.Text, out var lights) || lights < 0 || lights > zone.Maximum) { count.Text = zone.LedCount.ToString(); return; }
                if (lights == zone.LedCount) return;
                Options.LightZones[$"{device.Name}|{zone.Name}"] = lights;
                Options.Save();
                var playing = App.Lighting.IsPlaying;
                await App.Lighting.ResizeAsync(device, zone, lights);
                if (playing) await PlayAsync();
            }
            count.LostFocus += async (_, _) => await Resize();
            count.KeyDown += async (_, e) => { if (e.Key == Key.Enter) await Resize(); };
            DockPanel.SetDock(count, Dock.Right);
            list.Children.Add(new DockPanel { Margin = new Thickness(0, 0, 0, 10), Children = { count, new TextBlock { Text = zone.Name, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis } } });
        }
    }

    private void DrawPreview() => stage.Colors = LightEffects.Render(Options.LightLook, clock.Elapsed.TotalSeconds, onStage.LedCount);

    /// <summary>One button for each device with lights, Lian Li first. The stage shows the chosen one.</summary>
    private void ShowStage(IEnumerable<LightDevice> all)
    {
        var devices = all.Where(d => d.LedCount > 0).OrderBy(d => d.IsOpenRgb).ThenBy(d => d.Kind == LightKind.Cooler ? 0 : 1).ThenByDescending(d => d.FanCount).ToList();
        shown.Children.Clear();
        foreach (var device in devices)
        {
            var button = new RadioButton { Content = device.Name, GroupName = "stage", IsChecked = device.Key == onStage.Key, Margin = new Thickness(0, 0, 8, 4), FontSize = 12, Padding = new Thickness(12, 0, 12, 0), Height = 30 };
            button.Checked += (_, _) => Present(device);
            shown.Children.Add(button);
        }
        if (devices.Find(d => d.Key == onStage.Key) is { } same) Present(same);
        else if (devices.Count > 0) ((RadioButton)shown.Children[0]).IsChecked = true;
        else Present(Example);
    }

    private void Present(LightDevice device)
    {
        onStage = device;
        stage.Layout = LightLayout.Create(device);
        DrawPreview();
    }

    /// <summary>Made-up devices, for "--shot".</summary>
    public void ShowSample() => ShowStage([new(0, "HydroShift II (pump and fans) × 3", LightKind.Cooler, 96) { Mac = "a", FanCount = 3 }, new(0, "UNI FAN CL × 3", LightKind.Wireless, 72) { Mac = "b", FanCount = 3 },
        new(0, "UNI FAN CL × 1", LightKind.Wireless, 24) { Mac = "c", FanCount = 1 }, new(0, "Universal Screen 8.8\"", LightKind.Screen, 60), new(0, "Memory", LightKind.Memory, 12)]);

    /// <summary>One circle for each colour the effect uses. The swatches change the one that is marked.</summary>
    private void ShowColors()
    {
        var count = LightEffects.ColorCount(Options.LightEffect);
        colorArea.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        slots.Children.Clear();
        for (var i = 0; i < count; i++)
        {
            var index = i;
            var circle = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Margin = new Thickness(0, 0, 8, 0), Background = Brush(Options.LightColors[i]), BorderThickness = new Thickness(3), BorderBrush = i == slot ? Brushes.White : Brushes.Transparent, Cursor = Cursors.Hand };
            circle.MouseLeftButtonUp += (_, _) => { slot = index; ShowColors(); };
            slots.Children.Add(circle);
        }
        hex.Text = $"#{Options.LightColors[slot]:X6}";
    }

    private void ReverseClicked(object sender, RoutedEventArgs e) { Options.LightReverse = reverse.IsChecked == true; Changed(); }

    private void Summarize()
    {
        var found = App.Lighting.Devices.Count(d => d.LedCount > 0);
        state.Text = string.Join("\n", App.Lighting.Problems.Prepend(found == 0 ? "No devices with lights were found." : $"{found} devices with lights."));
    }

    private void ShowValues()
    {
        speedText.Text = $"Speed: {speed.Value:F0}%";
        brightnessText.Text = $"Brightness: {brightness.Value:F0}%";
    }

    private void Changed()
    {
        Options.Save();
        delay.Stop();
        delay.Start();
    }

    private void SetColor(uint color)
    {
        Options.LightColors[slot] = color;
        ShowColors();
        Changed();
    }

    private void HexKey(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) HexChanged(sender, e); }

    private void HexChanged(object sender, RoutedEventArgs e)
    {
        var text = hex.Text.Trim().TrimStart('#');
        if (text.Length == 6 && uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var color)) { if (color != Options.LightColors[slot]) SetColor(color); }
        else hex.Text = $"#{Options.LightColors[slot]:X6}";
    }

    private void SliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded) return;
        Options.LightSpeed = (int)speed.Value;
        Options.LightBrightness = (int)brightness.Value;
        ShowValues();
        Changed();
    }

    private async Task<bool> ConnectAsync(bool asAdministrator)
    {
        search.IsEnabled = memory.IsEnabled = apply.IsEnabled = applyAll.IsEnabled = false;
        state.Text = "Looking for devices…";
        try
        {
            await App.Lighting.ConnectAsync(asAdministrator);
            var found = App.Lighting.Devices.Count(d => d.LedCount > 0);
            Summarize();
            if (asAdministrator && App.Lighting.Devices.All(d => d.Kind != LightKind.Memory)) state.Text += "\nOpenRGB found no memory lights that it can control.";
            return found > 0;
        }
        catch (IOException e) { state.Text = e.Message; return false; }
        finally
        {
            search.IsEnabled = memory.IsEnabled = applyAll.IsEnabled = true;
            SetPlaying(App.Lighting.IsPlaying);
        }
    }

    private void SetPlaying(bool playing)
    {
        apply.IsEnabled = !playing;
        stop.IsEnabled = playing;
    }

    private async Task PlayAsync()
    {
        await App.Lighting.PlayAsync(Options.LightLook, Options.IncludesLight);
        SetPlaying(true);
    }

    private async void SearchClicked(object sender, RoutedEventArgs e) => await ConnectAsync(false);
    private async void MemoryClicked(object sender, RoutedEventArgs e) => await ConnectAsync(true);

    private async void ApplyClicked(object sender, RoutedEventArgs e) => await ApplyAsync(false);
    private async void ApplyAllClicked(object sender, RoutedEventArgs e) => await ApplyAsync(true);

    private async Task ApplyAsync(bool toAll)
    {
        if (!await ConnectAsync(false)) return;
        if (toAll)
        {
            foreach (var device in App.Lighting.Devices.Where(d => d.LedCount > 0)) Options.LightDevices[device.Key] = true;
            ShowDevices(); // the ticks
        }
        Options.LightsOn = true;
        Options.Save();
        await PlayAsync();
        state.Text = string.Join("\n", App.Lighting.Problems.Prepend(toAll ? "Effect applied to all devices." : "Effect applied to the ticked devices."));
    }

    private async void StopClicked(object sender, RoutedEventArgs e)
    {
        await App.Lighting.StopAsync();
        SetPlaying(false);
        Options.LightsOn = false;
        Options.Save();
        state.Text = "Effect stopped. Wireless devices keep playing on their own; choose Off to turn them off.";
    }
}
