namespace LAdvancedConnect.Core;

/// <summary>Reads the wireless devices once a second and applies the chosen profiles.</summary>
public sealed class WirelessService : IDisposable
{
    /// <summary>Left on the fans when this program stops controlling them, because nothing follows the temperature after that.</summary>
    private const int ParkedPercent = 60;
    private CancellationTokenSource? running;
    private Task loop = Task.CompletedTask;
    private readonly HashSet<string> controlled = [];
    /// <summary>Pumps that had a profile since the connection opened, by address.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, PumpControl> pumps = [];
    private readonly Dictionary<string, FanControl> fans = [];
    /// <summary>What the log already says about each device. Speeds change all the time, so they alone are not written.</summary>
    private readonly Dictionary<string, (string? Profile, bool IsFallback)> logged = [];
    private long opened;
    private volatile Dictionary<string, double> targets = [];
    private readonly SemaphoreSlim opening = new(1, 1);
    /// <summary>Animations still to be confirmed by their device, by address.</summary>
    private readonly Dictionary<string, (WirelessLight Light, int Tries)> lights = [];
    private string address = "";

    public bool IsOpen => running is not null;
    public IReadOnlyList<WirelessDevice> Devices { get; private set; } = [];
    /// <summary>What the profile asks of a device now, in percent. Null when no profile controls it.</summary>
    public double? Target(string mac) => targets.TryGetValue(mac, out var percent) ? percent : null;
    /// <summary>Speed asked of a pump now. Null when this program does not control it.</summary>
    public (int Rpm, bool IsFallback)? PumpTarget(string mac) => pumps.TryGetValue(mac, out var pump) && pump.Rpm > 0 ? (pump.Rpm, pump.IsFallback) : null;
    /// <summary>Devices bound to this PC whose fans can follow a profile.</summary>
    public IReadOnlyList<WirelessDevice> OwnFans => [.. Devices.Where(d => d.MasterMac == address && d.HasFans)];
    /// <summary>Devices bound to this PC that have lights.</summary>
    public IReadOnlyList<LightDevice> Lights =>
        [.. Devices.Where(d => d.MasterMac == address && d.LedCount > 0).Select(d =>
            new LightDevice(0, d.FanCount > 0 ? $"{d.Model} × {d.FanCount}" : d.Model, d.IsPump ? LightKind.Cooler : LightKind.Wireless, d.LedCount) { Mac = d.Mac, FanCount = d.FanCount })];
    /// <summary>Raised on a worker thread.</summary>
    public event Action? Updated;
    public event Action<string>? Failed;
    public event Action<string>? LightFailed;

    public async Task OpenAsync()
    {
        await opening.WaitAsync();
        try { await OpenOnceAsync(); }
        finally { opening.Release(); }
    }

    /// <summary>Sends an animation to each chosen device. The devices keep playing it by themselves.</summary>
    public void Show(LightLook look, IEnumerable<LightDevice> chosen)
    {
        var id = Math.Max(1, (uint)DateTime.Now.TimeOfDay.TotalMilliseconds);
        var made = chosen.Select(d => (d.Mac!, Light: WirelessLight.Create(look, d.LedCount, id))).ToList();
        lock (lights)
        {
            lights.Clear();
            foreach (var (mac, light) in made) lights[mac] = (light, 0);
        }
    }

    private void SendLights(WirelessHub hub, List<WirelessDevice> all)
    {
        foreach (var device in all.Where(hub.IsMine))
        {
            WirelessLight light;
            lock (lights)
            {
                if (!lights.TryGetValue(device.Mac, out var wanted)) continue;
                if (device.Effect == wanted.Light.Id || wanted.Tries >= 5 || device.LedCount != wanted.Light.LedCount)
                {
                    if (device.Effect != wanted.Light.Id) LightFailed?.Invoke($"{device.Model} did not confirm the effect.");
                    lights.Remove(device.Mac);
                    continue;
                }
                light = wanted.Light;
                lights[device.Mac] = (light, wanted.Tries + 1);
            }
            hub.SetLight(device, light);
        }
    }

    private async Task OpenOnceAsync()
    {
        if (IsOpen) return;
        await loop;
        var hub = await Task.Run(() =>
        {
            var found = Core.Devices.Scan();
            Device Find(DeviceKind kind) => found.FirstOrDefault(d => d.Kind == kind) ?? throw new IOException("L-Wireless is not connected.");
            var sender = new WinUsbPipe(Find(DeviceKind.WirelessSender).Path);
            WinUsbPipe receiver;
            try { receiver = new WinUsbPipe(Find(DeviceKind.WirelessReceiver).Path); }
            catch { sender.Dispose(); throw; }
            var hub = new WirelessHub(sender, receiver);
            try { address = hub.Address; return hub; }
            catch { hub.Dispose(); throw; }
        });
        opened = Environment.TickCount64;
        pumps.Clear();
        fans.Clear();
        var stop = running = new CancellationTokenSource();
        loop = Task.Run(async () =>
        {
            using (hub)
                try
                {
                    while (!stop.IsCancellationRequested)
                    {
                        Step(hub);
                        try { await Task.Delay(1000, stop.Token); } catch (OperationCanceledException) { }
                    }
                    Park(hub);
                }
                catch (Exception e)
                {
                    Log.Write("Wireless stopped: " + e);
                    running = null;
                    Devices = [];
                    Failed?.Invoke(e.Message);
                }
        });
    }

    private void Step(WirelessHub hub)
    {
        // Without this the HydroShift II goes back to its own speed after about ten seconds.
        if (controlled.Count > 0 || !pumps.IsEmpty) hub.SendPresence();
        if (hub.List() is not { } all) return;
        Devices = [.. all.Where(d => !d.IsSender)];
        var wanted = new Dictionary<string, double>();
        foreach (var device in all.Where(d => d.HasFans && hub.IsMine(d)))
        {
            var profile = Settings.Current.FanProfiles.FirstOrDefault(p => p.Name == Settings.Current.WirelessProfiles.GetValueOrDefault(device.Mac));
            if (profile is not null)
            {
                if (!App.Status.HasRead && !profile.Fixed && Environment.TickCount64 - opened < 3000) continue; // no temperatures yet
                controlled.Add(device.Mac);
                if (!fans.TryGetValue(device.Mac, out var fan)) fans[device.Mac] = fan = new(device);
                var level = fan.Next(profile, App.Status.Current, Environment.TickCount64);
                wanted[device.Mac] = WirelessHub.Level(device, level) / 2.55;
                if (hub.SetLevel(all, device, level) && IsNews(device.Mac, profile.Name, fan.IsFallback)) Log.Write($"{device.Model} {device.Mac}: {profile.Name} asks {level / 2.55:F0}%{(fan.IsFallback ? " (no CPU temperature)" : "")}; now PWM {string.Join(",", device.Pwm)}, RPM {string.Join(",", device.Rpm)}, flags {device.Flags:X2}");
            }
            else if (controlled.Contains(device.Mac) && !hub.SetSpeed(all, device, ParkedPercent)) controlled.Remove(device.Mac); // until confirmed
        }
        targets = wanted;
        FollowPumps(hub, all);
        SendLights(hub, all);
        Updated?.Invoke();
    }

    private bool IsNews(string key, string? profile, bool isFallback)
    {
        if (logged.TryGetValue(key, out var last) && last == (profile, isFallback)) return false;
        logged[key] = (profile, isFallback);
        return true;
    }

    private void FollowPumps(WirelessHub hub, List<WirelessDevice> all)
    {
        foreach (var device in all.Where(d => d.IsPump && hub.IsMine(d)))
        {
            var chosen = Settings.Current.PumpProfiles.TryGetValue(device.Mac, out var name);
            if (!chosen && !pumps.ContainsKey(device.Mac)) continue;
            var profile = Settings.Current.FanProfiles.FirstOrDefault(p => p.Name == name);
            var now = Environment.TickCount64;
            if (chosen && !App.Status.HasRead && profile is { Fixed: false } && now - opened < 3000) continue; // no temperatures yet
            var pump = pumps.GetOrAdd(device.Mac, _ => new());
            pump.Step(hub, all, device, chosen, profile, App.Status.Current, Settings.Current.HydroShift, now);
            if (IsNews("pump " + device.Mac, chosen ? name : null, pump.IsFallback))
                Log.Write($"Pump {device.Mac}: {(chosen ? name : "no profile")} asks {pump.Rpm} RPM{(pump.IsFallback ? ", because there is no CPU temperature" : "")}; now {device.PumpRpm} RPM");
        }
    }

    /// <summary>Commands get lost on the radio now and then, so this repeats until every device reports the parked speed.</summary>
    private void Park(WirelessHub hub)
    {
        for (var i = 0; i < 8 && controlled.Count > 0; i++)
        {
            if (i > 0) Thread.Sleep(450);
            if (hub.List() is not { } all) continue;
            foreach (var device in all.Where(d => controlled.Contains(d.Mac) && d.HasFans && hub.IsMine(d)))
                if (device.Pwm.Take(device.FanCount).Min() >= ParkedPercent * 2.55 - 5 || !hub.SetSpeed(all, device, ParkedPercent)) controlled.Remove(device.Mac);
        }
        if (controlled.Count > 0) Log.Write("These fans did not confirm the parked speed: " + string.Join(", ", controlled));
        controlled.Clear();
        targets = [];
    }

    public async Task CloseAsync()
    {
        running?.Cancel();
        await loop;
        running = null;
        Devices = [];
    }

    public void Dispose() => Task.Run(CloseAsync).Wait(6000);
}
