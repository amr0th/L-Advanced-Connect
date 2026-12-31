using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LAdvancedConnect.Core;
using LAdvancedConnect.Pages;

namespace LAdvancedConnect;

/// <summary>A class, not a record: the list needs an identity that does not change when the page is created.</summary>
public sealed class MenuEntry(string glyph, string label, Func<UserControl> create)
{
    public string Glyph => glyph;
    public string Label => label;
    private UserControl? page;
    public UserControl Page => page ??= create();
}

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        (Width, Height) = (Math.Min(Width, SystemParameters.WorkArea.Width), Math.Min(Height, SystemParameters.WorkArea.Height));
        version.Text = "v" + typeof(App).Assembly.GetName().Version!.ToString(3);
        BuildMenu();
        App.Lighting.DevicesChanged += () => Dispatcher.BeginInvoke(() =>
        {
            openRgb.Text = App.Lighting.OpenRgbState;
            openRgbDot.Fill = (Brush)FindResource(App.Lighting.IsOpenRgbRunning ? "Good" : "Bad");
        });
        App.Status.Updated += _ => Dispatcher.BeginInvoke(() => ShowAlarm(App.Alarm.IsActive ? App.Alarm.Reason : null));
        SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)!.AddHook(KeepTaskbar);
        SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)!.AddHook(KeepSize);
    }

    /// <summary>Like the original, product entries only appear when the product is connected.</summary>
    private void BuildMenu()
    {
        var kinds = Devices.Scan().Select(d => d.Kind).ToHashSet();
        List<MenuEntry> entries =
        [
            new("\uE9D9", "System Info", () => new SystemInfoPage()),
            new("\uE9F5", "Fan Profiles", () => new FanProfilePage()),
            new("\uE790", "Quick Lighting", () => new LightingPage()),
        ];
        if (kinds.Contains(DeviceKind.UniversalScreen)) entries.Add(new("\uE7F4", "Universal Screen 8.8\"", () => new UniversalScreenPage(App.Screen, Settings.Current.UniversalScreen)));
        if (kinds.Contains(DeviceKind.HydroShift2))
            entries.Add(new("\uE9CA", "HydroShift II LCD-C", () => new UniversalScreenPage(App.HydroShift, Settings.Current.HydroShift)));
        if (kinds.Contains(DeviceKind.WirelessSender))
            entries.Add(new("\uE701", "L-Wireless", () => new WirelessPage()));
        entries.Add(new("\uE713", "Settings", () => new SettingsPage()));
        entries.Add(new("\uE946", "About", () => new AboutPage()));
        menu.ItemsSource = entries;
        // These pages feed the screens, so what was on them only returns once the page exists.
        if (App.IsNormalRun)
            foreach (var entry in entries.Where(e => (e.Label == ScreenModel.Universal.Name && Settings.Current.UniversalScreen.Playing is not null) || (e.Label == ScreenModel.HydroShift.Name && Settings.Current.HydroShift.Playing is not null)))
                _ = entry.Page;
        menu.SelectedIndex = 0;
    }

    private void ShowAlarm(string? reason)
    {
        if (reason is not null) alarmText.Text = reason;
        var visible = reason is not null ? Visibility.Visible : Visibility.Collapsed;
        if (alarm.Visibility == visible) return;
        alarm.Visibility = visible;
        alarmColor.BeginAnimation(SolidColorBrush.ColorProperty, reason is null || !SystemParameters.ClientAreaAnimation ? null
            : new System.Windows.Media.Animation.ColorAnimation(Color.FromRgb(0xC8, 0x10, 0x2E), Color.FromRgb(0x10, 0x3C, 0xD8), TimeSpan.FromSeconds(0.7)) { AutoReverse = true, RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever });
    }

    private void MenuChanged(object sender, SelectionChangedEventArgs e) => host.Content = (menu.SelectedItem as MenuEntry)?.Page;

    private void Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) ToggleMaximize(sender, e);
        else if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Minimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void ToggleMaximize(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CloseWindow(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || App.IsClosing || !App.IsNormalRun || !Settings.Current.KeepInTray) return;
        e.Cancel = true;
        host.Content = null; // stops the previews and animations of the page
        Hide();
        App.ExplainTray();
    }

    /// <summary>The first time the window opens. In the tray it is not shown at all, until <see cref="ShowAgain"/>.</summary>
    public void Open(bool minimized, bool inTray)
    {
        if (minimized && inTray) { host.Content = null; return; }
        if (minimized) (ShowActivated, WindowState) = (false, WindowState.Minimized); // does not take the keyboard from another program
        Show();
    }

    /// <summary>Back from the tray, or in front of the other windows.</summary>
    public void ShowAgain()
    {
        if (App.IsClosing) return;
        host.Content ??= (menu.SelectedItem as MenuEntry)?.Page;
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void ClipCorners(object sender, SizeChangedEventArgs e)
    {
        var radius = WindowState == WindowState.Maximized ? 0 : 14;
        root.Clip = new RectangleGeometry(new Rect(e.NewSize), radius, radius);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rectangle { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public Rectangle Monitor, Work; public int Flags; }
    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, int flags);
    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPosition { public IntPtr Window, After; public int X, Y, Width, Height, Flags; }
    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out Rectangle place);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, int flags);

    private Size lastGood;
    private long lastRepair;
    private int repairs;

    /// <summary>Window managers such as Seelen UI can make the window smaller than its minimum, and then the pages are cut off.</summary>
    private IntPtr KeepSize(IntPtr window, int message, IntPtr wide, IntPtr data, ref bool handled)
    {
        if (message != 0x0047) return IntPtr.Zero; // WM_WINDOWPOSCHANGED
        var place = Marshal.PtrToStructure<WindowPosition>(data);
        if ((place.Flags & 1) != 0 || IsIconic(window)) return IntPtr.Zero; // SWP_NOSIZE
        var scale = VisualTreeHelper.GetDpi(this);
        if (place.Width >= MinWidth * scale.DpiScaleX - 1 && place.Height >= MinHeight * scale.DpiScaleY - 1)
        {
            if (WindowState == WindowState.Normal) lastGood = new(place.Width / scale.DpiScaleX, place.Height / scale.DpiScaleY);
        }
        else Dispatcher.BeginInvoke(() => RepairSize(window));
        return IntPtr.Zero;
    }

    private void RepairSize(IntPtr window)
    {
        var scale = VisualTreeHelper.GetDpi(this);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (App.IsClosing || IsIconic(window) || !GetWindowRect(window, out var now) || !GetMonitorInfo(MonitorFromWindow(window, 2), ref info)) return;
        if (now.Right - now.Left >= MinWidth * scale.DpiScaleX - 1 && now.Bottom - now.Top >= MinHeight * scale.DpiScaleY - 1) return;
        // Another program that insists wins, or both would move the window for ever.
        if (Environment.TickCount64 - lastRepair > 10_000) repairs = 0;
        if (++repairs > 5) return;
        lastRepair = Environment.TickCount64;
        var good = lastGood.Width > 0 ? lastGood : new Size(1320, 860);
        var work = info.Work;
        int width = Math.Min((int)(good.Width * scale.DpiScaleX), work.Right - work.Left), height = Math.Min((int)(good.Height * scale.DpiScaleY), work.Bottom - work.Top);
        int x = Math.Clamp((now.Left + now.Right - width) / 2, work.Left, work.Right - width), y = Math.Clamp((now.Top + now.Bottom - height) / 2, work.Top, work.Bottom - height);
        SetWindowPos(window, IntPtr.Zero, x, y, width, height, 0x14); // SWP_NOZORDER | SWP_NOACTIVATE
    }

    /// <summary>A window without a frame would cover the taskbar when maximized.</summary>
    private static IntPtr KeepTaskbar(IntPtr window, int message, IntPtr wide, IntPtr data, ref bool handled)
    {
        if (message != 0x0024) return IntPtr.Zero; // WM_GETMINMAXINFO
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(window, 2), ref info)) return IntPtr.Zero;
        Marshal.WriteInt32(data, 8, info.Work.Right - info.Work.Left);   // ptMaxSize
        Marshal.WriteInt32(data, 12, info.Work.Bottom - info.Work.Top);
        Marshal.WriteInt32(data, 16, info.Work.Left - info.Monitor.Left); // ptMaxPosition
        Marshal.WriteInt32(data, 20, info.Work.Top - info.Monitor.Top);
        return IntPtr.Zero; // the minimum size is still set by WPF
    }

    public async Task SavePagesAsync(string folder)
    {
        Directory.CreateDirectory(folder);
        await Task.Delay(4000); // let the sensors start
        for (var i = 0; i < menu.Items.Count; i++)
        {
            menu.SelectedIndex = i;
            var tabs = FindTabs(((MenuEntry)menu.Items[i]).Page);
            for (var t = 0; t < Math.Max(1, tabs?.Items.Count ?? 1); t++)
            {
                if (tabs is not null) tabs.SelectedIndex = t;
                await Task.Delay(400);
                SavePicture(Path.Combine(folder, $"{i}-{t}.png"));
            }
            if (((MenuEntry)menu.Items[i]).Page is SystemInfoPage info)
            {
                if (tabs is not null) tabs.SelectedIndex = 0;
                await Task.Delay(300);
                info.ShowSample();
                ShowAlarm("Overheating: CPU 93 °C");
                await Task.Delay(150);
                SavePicture(Path.Combine(folder, $"{i}-sample.png"));
                ShowAlarm(null);
            }
            if (((MenuEntry)menu.Items[i]).Page is SettingsPage { Content: ScrollViewer scroll })
            {
                scroll.ScrollToEnd();
                await Task.Delay(150);
                SavePicture(Path.Combine(folder, $"{i}-end.png"));
            }
            if (((MenuEntry)menu.Items[i]).Page is LightingPage lights)
            {
                lights.ShowSample();
                await Task.Delay(300);
                SavePicture(Path.Combine(folder, $"{i}-sample.png"));
            }
            if (((MenuEntry)menu.Items[i]).Page is WirelessPage wireless)
            {
                var profiles = wireless.ShowSample();
                await Task.Delay(300);
                SavePicture(Path.Combine(folder, $"{i}-sample.png"));
                profiles.IsDropDownOpen = true;
                await Task.Delay(600);
                if (profiles.Template.FindName("PART_Popup", profiles) is System.Windows.Controls.Primitives.Popup { Child: FrameworkElement list }) SavePicture(Path.Combine(folder, $"{i}-list.png"), list);
                profiles.IsDropDownOpen = false;
            }
            if (((MenuEntry)menu.Items[i]).Page is UniversalScreenPage screen)
            {
                if (Environment.GetEnvironmentVariable("SHOT_PICTURE") is { } sample) { await screen.ShowPictureAsync(sample); SavePicture(Path.Combine(folder, $"{i}-gif.png")); }
                await screen.ShowThemesAsync(true);
                if (screen.IsRound) { SavePicture(Path.Combine(folder, $"{i}-temas.png")); continue; }
                SavePicture(Path.Combine(folder, $"{i}-temas-horizontais.png"));
                await screen.ShowThemesAsync(false);
                SavePicture(Path.Combine(folder, $"{i}-temas-verticais.png"));
            }
        }
        var question = new FFmpegWindow { ShowActivated = false };
        question.Show();
        await Task.Delay(300);
        SavePicture(Path.Combine(folder, "ffmpeg.png"), (FrameworkElement)question.Content);
        App.CloseCompletely();
    }

    private void SavePicture(string path) => SavePicture(path, root);

    private static void SavePicture(string path, FrameworkElement root)
    {
        var bitmap = new RenderTargetBitmap((int)(root.ActualWidth * 1.5), (int)(root.ActualHeight * 1.5), 144, 144, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    private static TabControl? FindTabs(DependencyObject parent) =>
        LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>().Select(c => c as TabControl ?? FindTabs(c)).FirstOrDefault(t => t is not null);
}
