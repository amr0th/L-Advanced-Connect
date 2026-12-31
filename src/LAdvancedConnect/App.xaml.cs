using System.Windows;
using LAdvancedConnect.Core;

namespace LAdvancedConnect;

public partial class App : Application
{
    public static SystemStatus Status { get; } = new();
    public static ScreenService Screen { get; } = new(ScreenModel.Universal);
    public static ScreenService HydroShift { get; } = new(ScreenModel.HydroShift);
    public static WirelessService Wireless { get; } = new();
    public static LightingService Lighting { get; } = new(Wireless);
    public static HeatAlarm Alarm { get; } = new();

    /// <summary>False in the test modes that must not touch the devices by themselves.</summary>
    public static bool IsNormalRun { get; private set; }
    /// <summary>The window may no longer hide instead of closing.</summary>
    public static bool IsClosing { get; private set; }
    private static TrayIcon? tray;

    /// <summary>Ends the window, the device control and OpenRGB.</summary>
    public static void CloseCompletely()
    {
        IsClosing = true;
        Current.Shutdown();
    }

    /// <summary>The icon only exists while the user wants the program to stay open.</summary>
    public static void UpdateTray() { if (tray is not null) tray.IsVisible = Settings.Current.KeepInTray; }
    public static void ExplainTray() => tray?.Explain();
    public static void Listen() => SingleInstance.Hold(() => Current?.Dispatcher.BeginInvoke(() => (Current.MainWindow as MainWindow)?.ShowAgain()));

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        IsClosing = true;
        base.OnSessionEnding(e);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.Message, "L-Advanced-Connect", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
        // "--no-prompt" is a normal start that never asks for administrator rights.
        IsNormalRun = e.Args is [] or ["--no-prompt"];
        if (IsNormalRun && SingleInstance.ShowOther()) { IsNormalRun = false; Shutdown(); return; }
        if (IsNormalRun) AppFolder.TakeOver();
        Settings.IsFrozen = e.Args is ["--shot", _];
        // The installer uses it after an update, so that the program still opens with Windows.
        if (e.Args is ["--repair-logon"]) { Settings.RepairLogon(); Shutdown(); return; }
        if (e.Args is [] && Settings.Current.RunAsAdministrator && !Administrator.IsActive && Administrator.OpenCopy()) { IsNormalRun = false; Shutdown(); return; }
        if (IsNormalRun) Listen();
        Status.WirelessDevices = () => Wireless.Devices;
        Status.Start();
        if (e.Args is ["--screen-test", var log]) { _ = TestScreenAsync(log); return; }
        if (e.Args is ["--wireless-list", var wireless]) { _ = ListWirelessAsync(wireless); return; }
        if (e.Args is ["--profile-test", var profileLog]) { _ = ListWirelessAsync(profileLog, 25); return; }
        if (e.Args is ["--fan-test", var fanLog]) { _ = TestFansAsync(fanLog); return; }
        if (e.Args is ["--theme-shot", var themes]) { _ = SaveThemesAsync(themes); return; }
        if (e.Args is ["--light-test", var lightLog]) { _ = TestLightsAsync(lightLog); return; }
        if (e.Args is ["--alarm-test", var alarmLog]) { _ = TestAlarmAsync(alarmLog); return; }
        var window = new MainWindow();
        MainWindow = window;
        if (IsNormalRun)
        {
            tray = new(window.ShowAgain, CloseCompletely);
            UpdateTray();
        }
        window.Open(IsNormalRun && Settings.Current.StartMinimized, Settings.Current.KeepInTray);
        // "--shot <folder>" saves a picture of every page and closes. It never talks to the devices.
        if (e.Args is ["--shot", var folder]) _ = window.SavePagesAsync(folder);
        else { WatchHeat(); _ = StartLightsAsync(); }
        if (IsNormalRun) _ = Task.Run(Settings.RepairLogon);
        if (IsNormalRun && Settings.Current.AskForFFmpeg && PanelVideo.FFmpeg() is null) FFmpegWindow.Open();
    }

    private static void WatchHeat()
    {
        Alarm.Changed += active =>
        {
            Log.Write(active ? "Emergency lights on. " + Alarm.Reason : "Emergency lights off.");
            _ = SetLightsAsync(active);
        };
        Status.Updated += reading => Alarm.Update(Settings.Current, reading, DateTime.Now);
    }

    private static async Task SetLightsAsync(bool active)
    {
        try { await Lighting.SetAlarmAsync(active); }
        catch (Exception e) { Log.Write("ERROR in the emergency lights: " + e); }
    }

    /// <summary>"--alarm-test &lt;log&gt;" plays the saved effect, the emergency lights for ten seconds, and the saved effect again. It changes no speeds.</summary>
    private async Task TestAlarmAsync(string log)
    {
        void Note(string text) => System.IO.File.AppendAllText(log, $"{DateTime.Now:HH:mm:ss.fff} {text}\n");
        void Effects(string name) => Note($"{name}: playing={Lighting.IsPlaying}, wireless effects {string.Join(" ", Wireless.Devices.Select(d => $"{d.Effect:X8}"))}");
        var code = 0;
        Settings.Current.WirelessProfiles = Settings.Current.PumpProfiles = []; // not saved
        Lighting.Failed += message => { Note("ERROR " + message); code = 1; };
        Wireless.LightFailed += message => { Note("ERROR " + message); code = 1; };
        try
        {
            await Lighting.ConnectAsync(false);
            foreach (var problem in Lighting.Problems) Note("problem: " + problem);
            Note("lights: " + string.Join(", ", Lighting.Devices.Select(d => $"{d.Name}={Settings.Current.IncludesLight(d)}")));
            WatchHeat();
            Alarm.Changed += active => Note($"alarm {active}: {Alarm.Reason}");
            await Lighting.PlayAsync(Settings.Current.LightLook, Settings.Current.IncludesLight);
            await Task.Delay(6000);
            Effects("saved effect");
            Alarm.Test(DateTime.Now);
            await Task.Delay(8000);
            Effects("alarm");
            await Task.Delay(9000);
            Effects("after");
        }
        catch (Exception e) { Note("ERROR " + e); code = 1; }
        Note("end " + code);
        Shutdown(code);
    }

    /// <summary>Opens OpenRGB together with this program, and brings the last effect back.</summary>
    private static async Task StartLightsAsync()
    {
        Log.Write($"Started: {Environment.ProcessPath}, administrator={Administrator.IsActive}");
        try { await Lighting.ConnectAsync(false); }
        catch (Exception e) { Log.Write("ERROR while connecting the lights: " + e); return; }
        finally { Lighting.KeepConnected(); }
        foreach (var problem in Lighting.Problems) Log.Write(problem);
        Log.Write("Lights: " + string.Join(", ", Lighting.Devices.Select(d => $"{d.Name} ({d.LedCount})")));
        if (Settings.Current.LightsOn && !Lighting.IsPlaying) await Lighting.PlayAsync(Settings.Current.LightLook, Settings.Current.IncludesLight);
    }

    /// <summary>"--screen-test &lt;log&gt;" shows sensors, brightness changes and the clock on the real 8.8" screen.</summary>
    private async Task TestScreenAsync(string log)
    {
        void Note(string text) => System.IO.File.AppendAllText(log, $"{DateTime.Now:HH:mm:ss.fff} {text}\n");
        var code = 0;
        try
        {
            await Task.Delay(2500); // let the sensors start
            await Screen.ConnectAsync();
            Note($"firmware {Screen.Firmware}");
            async Task Frames(string name, int count, Func<System.Windows.Media.Imaging.BitmapSource> draw)
            {
                for (var i = 0; i < count; i++)
                {
                    var jpeg = ScreenArt.ToPanelJpeg(draw(), Settings.Current.UniversalScreen.Turn);
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    await Screen.ShowAsync(jpeg);
                    Note($"{name} {i + 1}/{count}: {jpeg.Length} bytes, {watch.ElapsedMilliseconds} ms");
                    await Task.Delay(1000);
                }
            }
            await Screen.SetBrightnessAsync(80);
            await Frames("sensors", 8, () => ScreenArt.Sensors(Status.Current, Settings.Current.Temperature));
            await Screen.SetBrightnessAsync(20);
            Note("brightness 20%");
            await Frames("sensors", 3, () => ScreenArt.Sensors(Status.Current, Settings.Current.Temperature));
            await Screen.SetBrightnessAsync(80);
            Note("brightness 80%");
            await Frames("clock", 6, () => ScreenArt.Clock(DateTime.Now));
            Note("OK");
        }
        catch (Exception e) { Note("ERROR " + e); code = 1; }
        Shutdown(code);
    }

    /// <summary>"--profile-test &lt;log&gt;" applies the saved profiles for 25 seconds.
    /// "--wireless-list &lt;log&gt;" reads the wireless devices for ten seconds. It sends no speeds and no lights.</summary>
    private async Task ListWirelessAsync(string log, int seconds = 0)
    {
        void Note(string text) => System.IO.File.AppendAllText(log, $"{DateTime.Now:HH:mm:ss.fff} {text}\n");
        var code = 0;
        if (seconds == 0) Settings.Current.WirelessProfiles = Settings.Current.PumpProfiles = []; // not saved
        Wireless.Failed += message => { Note("ERROR " + message); code = 1; };
        Wireless.Updated += () =>
        {
            foreach (var d in Wireless.Devices)
                Note($"{d.Model}: type {d.Type}, {d.FanCount} fans, models {string.Join(",", d.FanModels)}, RPM {string.Join(",", d.Rpm)}, PWM {string.Join(",", d.Pwm)}, channel {d.Channel}, slot {d.Slot}, firmware {d.Firmware}, effect {d.Effect:X8}, profile asks {Wireless.Target(d.Mac):F0}%");
        };
        try { await Wireless.OpenAsync(); await Task.Delay(seconds > 0 ? seconds * 1000 : 10_000); await Wireless.CloseAsync(); }
        catch (Exception e) { Note("ERROR " + e); code = 1; }
        Note("end " + code);
        Shutdown(code);
    }

    /// <summary>"--fan-test &lt;log&gt;" sets the wireless fans to 100%, without and with the presence message, and leaves them at 60%. Never lower, and the pump is only read.</summary>
    private async Task TestFansAsync(string log)
    {
        void Note(string text) => System.IO.File.AppendAllText(log, $"{DateTime.Now:HH:mm:ss.fff} {text}\n");
        var code = 0;
        try
        {
            await Task.Run(() =>
            {
                var found = Devices.Scan();
                using var hub = new WirelessHub(new WinUsbPipe(found.First(d => d.Kind == DeviceKind.WirelessSender).Path), new WinUsbPipe(found.First(d => d.Kind == DeviceKind.WirelessReceiver).Path));
                Note("sender " + hub.Address);
                void Phase(string name, int seconds, double? percent, bool presence)
                {
                    Note($"--- {name}");
                    for (var i = 0; i < seconds; i++)
                    {
                        if (presence) hub.SendPresence();
                        if (hub.List() is { } all)
                            foreach (var d in all.Where(d => d.HasFans))
                            {
                                var sent = percent is { } p && hub.IsMine(d) && hub.SetSpeed(all, d, p);
                                Note($"{d.Model}: mine {hub.IsMine(d)}, RPM {string.Join(",", d.Rpm)}, PWM {string.Join(",", d.Pwm)}, flags {d.Flags:X2}, channel {d.Channel}, slot {d.Slot}, firmware {d.Firmware}{(sent ? ", SENT" : "")}");
                            }
                        else Note("reading lost");
                        System.Threading.Thread.Sleep(1000);
                    }
                }
                Phase("reading only", 3, null, false);
                try
                {
                    Phase("100%", 8, 100, false);
                    Phase("100% with presence", 8, 100, true);
                }
                finally { Phase("60% with presence", 8, 60, true); }
            });
        }
        catch (Exception e) { Note("ERROR " + e); code = 1; }
        Note("end " + code);
        Shutdown(code);
    }

    /// <summary>"--theme-shot &lt;folder&gt;" saves a picture of every theme and a list of problems. It never talks to the devices.</summary>
    private async Task SaveThemesAsync(string folder)
    {
        System.IO.Directory.CreateDirectory(folder);
        await Task.Delay(2500); // let the sensors start
        var lines = await Task.Run(() => ThemeLibrary.List(ScreenModel.Universal).Concat(ThemeLibrary.List(ScreenModel.HydroShift)).AsParallel().AsOrdered().WithDegreeOfParallelism(4).Select(entry =>
        {
            var name = System.IO.Path.GetFileNameWithoutExtension(entry.Path);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var theme = ThemeFile.Load(entry.Path);
                using var renderer = new ThemeRenderer(theme);
                var loaded = watch.ElapsedMilliseconds;
                using var picture = renderer.Render(Status.Current, DateTime.Now, false, false);
                picture.Save(System.IO.Path.Combine(folder, name + ".png"));
                using var overlay = renderer.Render(Status.Current, DateTime.Now, false, theme.HasVideo);
                var png = ThemeRenderer.ToPanelPng(overlay, 0).Length;
                var (original, raw) = ThemeLibrary.Video(theme, entry);
                var info = raw is null ? null : H264Info.Read(raw);
                return $"{name}: '{theme.Name}' {theme.Width}x{theme.Height}, {theme.Elements.Count} elements, {loaded} ms, overlay {png} bytes, video={theme.VideoName ?? "-"} original={original is not null} raw={info}"
                    + $", missing fonts: {string.Join("; ", renderer.MissingFonts)}";
            }
            catch (Exception e) { return $"{name}: ERROR {e}"; }
        }).ToList());
        System.IO.File.WriteAllLines(System.IO.Path.Combine(folder, "temas.txt"), lines);
        Shutdown();
    }

    /// <summary>"--light-test &lt;log&gt;" plays each effect for a moment on the memory, keyboard and mouse.</summary>
    private async Task TestLightsAsync(string log)
    {
        void Note(string text) => System.IO.File.AppendAllText(log, $"{DateTime.Now:HH:mm:ss.fff} {text}\n");
        var code = 0;
        Lighting.Failed += message => { Note("ERROR " + message); code = 1; };
        try
        {
            await Lighting.ConnectAsync(false, false); // OpenRGB only
            foreach (var problem in Lighting.Problems) Note("ERROR " + problem);
            foreach (var d in Lighting.Devices) Note($"{d.Kind}: {d.Name}, {d.LedCount} lights, zones [{string.Join("; ", d.Zones)}], included={Settings.Current.IncludesLight(d)}");
            foreach (var effect in Enum.GetValues<LightEffect>())
            {
                await Lighting.PlayAsync(new LightLook(effect, [0x17BEFF, 0xFF0040, 0x00FF3C, 0xFFD500], 70), d => d.IsOpenRgb && Settings.Current.IncludesLight(d));
                await Task.Delay(1000);
                Note($"{effect}: {(Lighting.IsPlaying ? "ok" : "stopped")}");
            }
        }
        catch (Exception e) { Note("ERROR " + e); code = 1; }
        await Lighting.StopAsync();
        Note("end " + code);
        Shutdown(code);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SingleInstance.StopListening();
        tray?.Dispose();
        Screen.Dispose();
        HydroShift.Dispose();
        Lighting.Dispose();
        if (IsNormalRun) LightingService.EndLeftovers();
        Wireless.Dispose();
        Status.Dispose();
        base.OnExit(e);
    }
}
