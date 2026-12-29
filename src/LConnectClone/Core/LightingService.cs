using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LConnectClone.Core;

/// <summary>Starts OpenRGB in the background, on a port of its own, and streams the chosen effect to it. Also lights the 8.8" screen and the wireless devices.</summary>
public sealed class LightingService(WirelessService wireless) : IDisposable
{
    /// <summary>Not 6742: L-Connect 3 starts its own OpenRGB there.</summary>
    public const int Port = 6743;
    private static readonly string ConfigFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LConnectClone", "openrgb");

    private readonly SemaphoreSlim gate = new(1, 1);
    private const int ScreenLeds = 60;
    private static readonly LightDevice ScreenLight = new(0, "Universal Screen 8.8\"", LightKind.Screen, ScreenLeds);
    private volatile OpenRgbClient? client;
    private volatile IBulkPipe? screen;
    private IReadOnlyList<LightDevice> openRgb = [];
    private Process? server;
    private CancellationTokenSource? playing;
    private readonly SemaphoreSlim playGate = new(1, 1);
    private volatile Choice? chosen;
    private volatile bool alarm;

    private sealed record Choice(LightLook Look, Func<LightDevice, bool> Include);

    private Task loop = Task.CompletedTask;
    private readonly CancellationTokenSource closing = new();
    private Task keeper = Task.CompletedTask;

    public IReadOnlyList<LightDevice> Devices => [.. openRgb, .. screen is null ? [] : new[] { ScreenLight }, .. wireless.Lights];
    public bool IsOpenRgbRunning => client is not null;
    public string OpenRgbState => client is not null ? $"OpenRGB: running ({openRgb.Count} devices)" : Problems.FirstOrDefault(p => p.StartsWith("OpenRGB")) ?? "OpenRGB: not running";
    /// <summary>Why some devices are missing, after <see cref="ConnectAsync"/>.</summary>
    public IReadOnlyList<string> Problems { get; private set; } = [];
    /// <summary>An effect chosen by the user is on, or returns when the alarm ends.</summary>
    public bool IsPlaying => chosen is not null;
    /// <summary>Raised on a worker thread.</summary>
    public event Action? DevicesChanged;
    public event Action<string>? Failed;

    /// <summary>L-Connect 3 closes any program called OpenRGB.exe, so the copy must keep another name.</summary>
    public static string Executable => Path.Combine(AppContext.BaseDirectory, "OpenRGB", "OpenRGB-HyperX.exe");

    /// <param name="asAdministrator">Windows only lets an administrator reach the memory modules.</param>
    /// <param name="lianLi">Also open the lights of the 8.8" screen and the wireless devices.</param>
    public async Task ConnectAsync(bool asAdministrator, bool lianLi = true)
    {
        await gate.WaitAsync();
        var problems = new List<string>();
        try
        {
            List<Task> tasks = [Try("OpenRGB", () => ConnectOpenRgbAsync(asAdministrator))];
            if (lianLi) tasks.AddRange([Try("8.8\" screen", () => Task.Run(OpenScreen)), Try("L-Wireless", OpenWirelessAsync)]);
            await Task.WhenAll(tasks);
        }
        finally { Problems = problems; gate.Release(); }
        if (alarm) await StartAsync(); // also on the devices found now
        DevicesChanged?.Invoke();

        async Task Try(string name, Func<Task> action)
        {
            try { await action(); }
            catch (Exception e)
            {
                // One device that fails must not stop the others.
                if (e is not IOException) Log.Write($"{name}: {e}");
                lock (problems) problems.Add($"{name}: {e.Message}");
            }
        }
    }

    /// <summary>From now on, OpenRGB is connected again whenever it is missing. An effect that is on returns by itself.</summary>
    public void KeepConnected()
    {
        if (keeper.IsCompleted && !closing.IsCancellationRequested) keeper = Task.Run(KeepConnectedAsync);
    }

    private async Task KeepConnectedAsync()
    {
        // A server that keeps failing or falling is tried less and less often: each start also makes OpenRGB write a log.
        var pause = 2;
        long nextTry = 0, connected = 0;
        string? logged = null;
        try
        {
            while (true)
            {
                await Task.Delay(2000, closing.Token);
                // Without an effect nothing is sent, so nobody else would notice that the server is gone.
                if (client is { IsLost: true } lost) Drop(lost, "The connection to OpenRGB was lost.");
                if (client is not null)
                {
                    if (Environment.TickCount64 - connected > 60_000) pause = 2;
                    continue;
                }
                if (Environment.TickCount64 < nextTry) continue;
                await gate.WaitAsync(closing.Token);
                string? problem = null;
                try
                {
                    if (client is not null) continue; // the user was faster
                    try { await ConnectOpenRgbAsync(false); }
                    catch (Exception e) when (e is not OperationCanceledException) { problem = "OpenRGB: " + e.Message; }
                    Problems = [.. Problems.Where(p => !p.StartsWith("OpenRGB")), .. problem is null ? [] : new[] { problem }];
                }
                finally { gate.Release(); }
                if (problem is null) Log.Write($"OpenRGB: connected again ({openRgb.Count} devices)");
                else if (problem != logged) Log.Write(problem + " Trying again.");
                if (problem is null || problem != logged) DevicesChanged?.Invoke();
                logged = problem;
                connected = Environment.TickCount64;
                nextTry = connected + pause * 1000;
                pause = Math.Min(pause * 2, 300);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Log.Write("ERROR while keeping OpenRGB connected: " + e); }
    }

    /// <summary>Forgets a dead connection, but never the one that replaced it.</summary>
    private void Drop(OpenRgbClient link, string reason)
    {
        var current = Interlocked.CompareExchange(ref client, null, link) == link;
        link.Dispose();
        if (!current) return;
        openRgb = [];
        Log.Write("OpenRGB: " + reason);
        DevicesChanged?.Invoke();
        Failed?.Invoke(reason);
    }

    private void OpenScreen()
    {
        if (screen is null && Core.Devices.Scan().FirstOrDefault(d => d.Kind == DeviceKind.UniversalScreenLight) is { } found) screen = new WinUsbPipe(found.Path);
    }

    private async Task OpenWirelessAsync()
    {
        if (Core.Devices.Scan().All(d => d.Kind != DeviceKind.WirelessSender)) return;
        await wireless.OpenAsync();
        for (var i = 0; i < 30 && wireless.Devices.Count == 0; i++) await Task.Delay(100);
    }

    /// <summary>Tells OpenRGB how many lights are on a header of the motherboard.</summary>
    public async Task ResizeAsync(LightDevice device, LightZone zone, int count)
    {
        await HaltAsync();
        await Task.Run(async () =>
        {
            if (client is not { } link) return;
            link.Resize(device, zone, Math.Clamp(count, 0, zone.Maximum));
            await Task.Delay(500);
            openRgb = link.Devices();
        });
        if (alarm) await StartAsync();
        DevicesChanged?.Invoke();
    }

    private async Task ConnectOpenRgbAsync(bool asAdministrator)
    {
        await Task.Run(async () =>
        {
            if (client is not null && !asAdministrator) return;
            if (asAdministrator) await CloseAsync();
            var link = TryOpen() ?? await StartServerAsync(asAdministrator);
            // The effect uses the connection as soon as it is in "client", so it must be ready before.
            try { openRgb = await WaitForDevicesAsync(link); }
            catch { link.Dispose(); throw; }
            client = link;
        });
    }

    private static OpenRgbClient? TryOpen()
    {
        try { return new OpenRgbClient(Port); }
        catch (IOException) { return null; }
    }

    private async Task<OpenRgbClient> StartServerAsync(bool asAdministrator)
    {
        closing.Token.ThrowIfCancellationRequested();
        if (!File.Exists(Executable)) throw new IOException($"OpenRGB was not found at {Executable}.");
        Directory.CreateDirectory(ConfigFolder);
        var config = Path.Combine(ConfigFolder, "OpenRGB.json");
        // The lights of the 8.8" screen belong to this program, and only one can open them.
        if (!File.Exists(config))
            File.WriteAllText(config, JsonSerializer.Serialize(new { Detectors = new { detectors = new Dictionary<string, bool> { ["Lian Li Universal Screen"] = false } } }));
        SetServerLog(config, Settings.Current.LogOn);
        var info = new ProcessStartInfo(Executable, $"--server --server-host 127.0.0.1 --server-port {Port} --noautoconnect --config \"{ConfigFolder}\"")
        {
            UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden, Verb = asAdministrator ? "runas" : "",
        };
        try { server = Process.Start(info); }
        catch (Win32Exception e) { throw new IOException(e.NativeErrorCode == 1223 ? "Administrator permission was refused." : e.Message, e); }
        for (var i = 0; i < 60; i++)
        {
            if (TryOpen() is { } link) return link;
            if (server is { HasExited: true }) throw new IOException("OpenRGB closed while it was starting.");
            await Task.Delay(500, closing.Token);
        }
        EndLeftovers(); // or the next try would start a second one
        throw new IOException("OpenRGB started but did not answer within 30 seconds.");
    }

    /// <summary>OpenRGB writes one file for each start and keeps the last ten.</summary>
    private static void SetServerLog(string config, bool on)
    {
        try
        {
            if (JsonNode.Parse(File.ReadAllText(config)) is not JsonObject root) return;
            var log = root["LogManager"] as JsonObject;
            if (((bool?)log?["log_file"] ?? true) == on) return;
            if (log is null) root["LogManager"] = log = [];
            log["log_file"] = on;
            File.WriteAllText(config, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException) { } // only its log
    }

    /// <summary>The server answers before it has found everything, so wait until the list stops growing.</summary>
    private async Task<IReadOnlyList<LightDevice>> WaitForDevicesAsync(OpenRgbClient link)
    {
        var last = -1;
        for (var i = 0; i < 20; i++)
        {
            var found = link.Devices();
            if (found.Count > 0 && found.Count == last) return RestoreZones(link, found);
            last = found.Count;
            await Task.Delay(1000, closing.Token);
        }
        return link.Devices();
    }

    private static IReadOnlyList<LightDevice> RestoreZones(OpenRgbClient link, IReadOnlyList<LightDevice> found)
    {
        var changed = false;
        foreach (var device in found)
            foreach (var zone in device.Zones)
                if (Settings.Current.LightZones.TryGetValue($"{device.Name}|{zone.Name}", out var count) && count != zone.LedCount && count <= zone.Maximum)
                {
                    link.Resize(device, zone, count);
                    changed = true;
                }
        return changed ? link.Devices() : found;
    }

    /// <summary>Lights go to 0x11 packets of up to 20.</summary>
    public static IEnumerable<byte[]> ScreenPackets(uint[] colors)
    {
        for (var at = 0; at < colors.Length; at += 20)
        {
            var packet = new byte[64];
            (packet[0], packet[1]) = (0x11, (byte)at);
            for (var i = 0; i < 20 && at + i < colors.Length; i++)
                (packet[4 + i * 3], packet[5 + i * 3], packet[6 + i * 3]) = ((byte)(colors[at + i] >> 16), (byte)(colors[at + i] >> 8), (byte)colors[at + i]);
            yield return packet;
        }
    }

    public async Task PlayAsync(LightLook look, Func<LightDevice, bool> include)
    {
        chosen = new(look, include);
        await StartAsync();
    }

    /// <summary>While the alarm is on, its lights replace the effect on the devices the user chose. Then the effect returns.</summary>
    public async Task SetAlarmAsync(bool on)
    {
        if (alarm == on) return;
        alarm = on;
        // Wireless devices repeat the last animation by themselves, so there must always be another one after the alarm.
        if (!on) chosen ??= Saved;
        await StartAsync();
    }

    private static Choice Saved => new(Settings.Current.LightLook, Settings.Current.IncludesLight);

    private async Task StartAsync()
    {
        await playGate.WaitAsync();
        try
        {
            await EndLoopAsync();
            if ((alarm ? new Choice(HeatAlarm.Look, Settings.Current.IncludesLight) : chosen) is { } next) Start(next.Look, next.Include);
        }
        finally { playGate.Release(); }
    }

    private void Start(LightLook look, Func<LightDevice, bool> include)
    {
        var stop = playing = new CancellationTokenSource();
        loop = Task.Run(async () =>
        {
            try
            {
                wireless.Show(look, wireless.Lights.Where(include));
                await StreamAsync(look, include, stop.Token);
            }
            catch (OperationCanceledException) { }
            catch (IOException e)
            {
                chosen = null;
                Failed?.Invoke(e.Message);
            }
        });
    }

    private async Task StreamAsync(LightLook look, Func<LightDevice, bool> include, CancellationToken stop)
    {
        var clock = Stopwatch.StartNew();
        var still = LightEffects.IsStill(look.Effect);
        var active = new List<LightDevice>();
        OpenRgbClient? known = null;
        for (var frame = 0; ; frame++)
        {
            stop.ThrowIfCancellationRequested();
            if (screen is { } pipe && include(ScreenLight) && (!still || frame % 4 == 0))
                try { foreach (var packet in ScreenPackets(LightEffects.Render(look, clock.Elapsed.TotalSeconds, ScreenLeds))) pipe.Write(packet); }
                catch (IOException e) { screen = null; pipe.Dispose(); DevicesChanged?.Invoke(); Failed?.Invoke("8.8\" screen: " + e.Message); }
            if (client is { } link)
                try { PlayOpenRgb(link, frame); }
                catch (IOException e) { Drop(link, e.Message); }
            await Task.Delay(still ? 500 : 50, stop);
        }

        void PlayOpenRgb(OpenRgbClient link, int frame)
        {
            link.Drain();
            var refresh = link != known || link.ListChanged; // also after it was connected again
            known = link;
            if (refresh)
            {
                if (frame > 0) { openRgb = link.Devices(); DevicesChanged?.Invoke(); }
                active = [.. openRgb.Where(d => d.LedCount > 0 && include(d))];
                active.ForEach(link.TakeControl);
            }
            foreach (var device in active)
            {
                if (still && !refresh) continue; // OpenRGB keeps the last colours by itself
                if (device.Kind == LightKind.Memory && frame % 2 == 1) continue; // the memory bus is slow
                link.SetColors(device, LightEffects.Render(look, clock.Elapsed.TotalSeconds, device.LedCount));
            }
        }
    }

    /// <summary>Asked by the user, so it also silences the alarm lights until the next alarm.</summary>
    public async Task StopAsync()
    {
        (chosen, alarm) = (null, false);
        await HaltAsync();
    }

    private async Task HaltAsync()
    {
        await playGate.WaitAsync();
        try { await EndLoopAsync(); }
        finally { playGate.Release(); }
    }

    private async Task EndLoopAsync()
    {
        playing?.Cancel();
        await loop;
        playing = null;
    }

    /// <summary>Also ends the OpenRGB this program started. One started as administrator stays, and is reused next time.</summary>
    private async Task CloseAsync()
    {
        chosen = null;
        await HaltAsync();
        client?.Dispose();
        client = null;
        openRgb = [];
        try { if (server is { HasExited: false }) { server.Kill(); server.WaitForExit(3000); } }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { }
        server = null;
    }

    /// <summary>Also the OpenRGB that an earlier run left open. Only the copy that belongs to this program.</summary>
    public static void EndLeftovers()
    {
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Executable)))
            using (process)
                try
                {
                    if (!string.Equals(process.MainModule?.FileName, Executable, StringComparison.OrdinalIgnoreCase)) continue;
                    process.Kill();
                    process.WaitForExit(3000);
                }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException) { Log.Write("OpenRGB could not be closed: " + e.Message); }
    }

    public void Dispose()
    {
        if (alarm && wireless.IsOpen)
        {
            // Otherwise the wireless devices would go on flashing after the program closes.
            var back = chosen ?? Saved;
            alarm = false;
            wireless.Show(back.Look, wireless.Lights.Where(back.Include));
            Thread.Sleep(2500);
        }
        closing.Cancel();
        keeper.Wait(6000);
        Task.Run(CloseAsync).Wait(5000);
        screen?.Dispose();
    }
}
