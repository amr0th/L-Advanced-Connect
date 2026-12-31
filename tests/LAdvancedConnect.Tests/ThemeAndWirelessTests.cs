using System.IO.Compression;
using LAdvancedConnect.Core;
using Xunit;

namespace LAdvancedConnect.Tests;

public class ThemeAndWirelessTests(Xunit.Abstractions.ITestOutputHelper log)
{
    private const string Master = "AABBCCDDEEFF";

    private sealed class RadioPipe(Func<byte[], byte[]?> answer) : IBulkPipe
    {
        public readonly List<byte[]> Sent = [];
        private readonly Queue<byte> pending = new();
        public void Write(byte[] data) { Sent.Add(data); foreach (var b in answer(data) ?? []) pending.Enqueue(b); }
        public int? Read(byte[] buffer, TimeSpan timeout)
        {
            if (pending.Count == 0) return null;
            var n = Math.Min(buffer.Length, pending.Count);
            for (var i = 0; i < n; i++) buffer[i] = pending.Dequeue();
            return n;
        }
        public void Dispose() { }
    }

    private static byte[] Record(byte id, string master, byte type, byte fans, byte pwm, byte model = 20)
    {
        var r = new byte[42];
        r[0] = id;
        Convert.FromHexString(master).CopyTo(r, 6);
        (r[12], r[13], r[18], r[19], r[24], r[41]) = (8, id, type, fans, model, 28);
        (r[28], r[29], r[32], r[34]) = (0x84, 0xB0, 0x10, 0x20); // flag + 1200 rpm, firmware 0x12
        r.AsSpan(36, 4).Fill(pwm);
        return r;
    }

    private static (WirelessHub Hub, RadioPipe Sender) Hub(params byte[][] records)
    {
        var sender = new RadioPipe(p => p[0] == 0x11 ? [0x11, .. Convert.FromHexString(Master), .. new byte[57]] : null);
        var receiver = new RadioPipe(_ => { var page = new byte[434]; (page[0], page[1]) = (0x10, (byte)records.Length); for (var i = 0; i < records.Length; i++) records[i].CopyTo(page, 4 + i * 42); return page; });
        return (new WirelessHub(sender, receiver), sender);
    }

    [Fact]
    public void Wireless_list_is_read()
    {
        var (hub, _) = Hub(Record(9, Master, 255, 0, 0), Record(1, Master, 0, 13, 100));
        var fans = hub.List()![1];
        Assert.Equal((3, 1200, 0x12, "UNI FAN SL V3"), (fans.FanCount, fans.Rpm[0], fans.Firmware, fans.Model));
        Assert.True(hub.IsMine(fans));
        var cooler = fans with { Type = 10, Rpm = [1200, 1210, 1190, 2400] };
        Assert.Equal("2400", ThemeData.Get("PUMP", "", new Reading { Pump = cooler.PumpRpm }, DateTime.Now, false).Text);
    }

    [Fact]
    public void Speed_goes_only_to_own_fans_and_never_unbinds()
    {
        var (hub, sender) = Hub(Record(9, Master, 255, 0, 0), Record(1, "010203040506", 0, 3, 100), Record(2, Master, 10, 3, 100), Record(3, Master, 0, 3, 100));
        var all = hub.List()!;
        Assert.Throws<ArgumentException>(() => hub.SetSpeed(all, all[1], 50)); // bound to someone else
        sender.Sent.Clear();
        // Water block: the fan command (16), not the pump command (33). The fans on the radiator never stop.
        Assert.True(hub.SetSpeed(all, all[2], 0));
        Assert.Equal(4, sender.Sent.Count);
        Assert.Equal([0x10, 0, 8, 2, 18, 16, 2], sender.Sent[0][..7]);
        Assert.Equal([1, 25, 25, 25, 25], sender.Sent[0][20..25]);
        sender.Sent.Clear();
        Assert.True(hub.SetSpeed(all, all[2], 3));
        Assert.Equal([1, 25, 25, 25, 25], sender.Sent[0][20..25]); // 10% at least
        Assert.Equal((0, 35), (WirelessHub.Level(all[3], 0), WirelessHub.Level(all[3], 1)));
        Assert.False(hub.SetSpeed(all, all[2] with { FanCount = 3 }, 100 / 2.55));
        sender.Sent.Clear();
        Assert.False(hub.SetSpeed(all, all[3], 100 / 2.55));
        Assert.Equal(4, sender.Sent.Count); // already there, and sent all the same
        sender.Sent.Clear();
        Assert.True(hub.SetSpeed(all, all[3], 5));
        Assert.Equal(4, sender.Sent.Count);
        Assert.Equal([0x10, 0, 8, 3, 18, 16, 3, 0, 0, 0, 0, 0, 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF, 3, 8, 2, 35, 35, 35, 35], sender.Sent[0][..25]); // second bound device, 14% at least
        Assert.Throws<ArgumentOutOfRangeException>(() => WirelessProtocol.Speed(all[3], 0, new byte[4]));
    }

    [Theory]
    [InlineData(10, 1600, 1500), InlineData(10, 1700, 1333), InlineData(10, 1800, 1140), InlineData(10, 1900, 963), InlineData(10, 2100, 640), InlineData(10, 2350, 150), InlineData(10, 2450, 35), InlineData(10, 2500, 10)]
    [InlineData(11, 1600, 1590), InlineData(11, 1900, 1300), InlineData(11, 2300, 900), InlineData(11, 2700, 469), InlineData(11, 2900, 210), InlineData(11, 3100, 45), InlineData(11, 3200, 0)]
    [InlineData(10, 0, 1500), InlineData(10, 9999, 10), InlineData(11, 0, 1590), InlineData(11, 9999, 0)]
    public void Pump_speeds_match_the_linux_program(byte type, int rpm, int timer)
    {
        var (hub, _) = Hub(Record(2, Master, type, 3, 100));
        Assert.Equal(timer, PumpProtocol.Timer(hub.List()![0], rpm));
    }

    [Fact]
    public void Pump_follows_its_profile_and_goes_to_full_speed_without_a_temperature()
    {
        var record = Record(2, Master, 10, 3, 100);
        record[40] = 7;
        var (hub, sender) = Hub(Record(9, Master, 255, 0, 0), Record(1, "010203040506", 10, 3, 100), record);
        var pump = new PumpControl();
        var profile = new FanProfile { Points = [[0, 0], [100, 100]] };
        var screen = new ScreenOptions { Brightness = 60, Turn = 180 };
        List<byte[]> Step(double? cpu, long now, bool chosen = true, FanProfile? used = null)
        {
            var all = hub.List()!;
            _ = hub.Address;
            sender.Sent.Clear();
            pump.Step(hub, all, all[2], chosen, used ?? profile, new Reading { CpuTemperature = cpu, At = now }, screen, now);
            return [.. sender.Sent.Chunk(4).Select(p => p.SelectMany(x => x[4..]).ToArray())];
        }
        var sent = Step(50, 0);
        Assert.Equal(2, sent.Count);
        Assert.Equal([18, 25, 2], sent[0][..3]);
        Assert.Equal([2, 8, 1, 8, 0], sent[0][14..19]); // slot, channel, first bound device, next number
        Assert.Equal([18, 33, 2], sent[1][..3]);
        Assert.Equal([2, 8, 1, 0, 50, 0, 0, 0, 0, 0, 3, 1, 1, 0, 0, 0, 0], sent[1][14..31]);
        Assert.Equal([60, 1, 0, 740 >> 8, 740 & 255, 2, 0], sent[1][43..50]); // 2050 RPM
        Assert.Equal(2050, pump.Rpm);
        Assert.Single(Step(50, 1000)); // waits two seconds before asking again
        sent = Step(50, 2000);
        Assert.Equal((2, 9), (sent.Count, sent[0][17]));
        record[40] = 9;
        Assert.Single(Step(50, 5000)); // answered
        Step(null, 9999);
        Assert.Equal((2050, false), (pump.Rpm, pump.IsFallback));
        Step(null, 10_000);
        Assert.Equal((2500, true), (pump.Rpm, pump.IsFallback));
        Step(20, 11_000);
        Assert.Equal((1780, false), (pump.Rpm, pump.IsFallback));
        Step(null, 60_000, true, new FanProfile { Fixed = true, FixedPercent = 0 });
        Assert.Equal(1600, pump.Rpm);
        Step(90, 61_000, false);
        Assert.Equal(2052, pump.Rpm);
        var list = hub.List()!;
        Assert.Throws<ArgumentException>(() => hub.SetPump(list, list[1], 2000, new Reading(), screen)); // bound to someone else
        Assert.Throws<ArgumentException>(() => hub.SetPump(list, list[0], 2000, new Reading(), screen)); // no pump
    }

    [Fact]
    public void Preview_has_a_place_for_every_light()
    {
        LightDevice[] devices = [.. new[] { 24, 9, 40, 52, 44, 26 }.Select(n => new LightDevice(0, "fans", LightKind.Wireless, n * 3) { Mac = "a", FanCount = 3 }),
            new(0, "block", LightKind.Cooler, 96) { Mac = "a", FanCount = 3 }, new(0, "block alone", LightKind.Cooler, 24) { Mac = "a" }, new(0, "screen", LightKind.Screen, 60),
            new(0, "strimer", LightKind.Wireless, 174) { Mac = "a" }, new(0, "keyboard", LightKind.Keyboard, 104), new(0, "mouse", LightKind.Mouse, 1), new(0, "OpenRGB cooler", LightKind.Cooler, 30)];
        foreach (var device in devices)
        {
            var layout = LightLayout.Create(device);
            Assert.Equal(device.LedCount, layout.Lights.Count);
            Assert.All(layout.Lights, l => Assert.True(l.X is >= 0 and <= 1 && l.Y is >= 0 and <= 1 && l.Part < layout.Parts.Count));
        }
        Assert.Equal([LightShape.Pump, LightShape.Fan, LightShape.Fan, LightShape.Fan], LightLayout.Create(devices[6]).Parts.Select(p => p.Shape));
        Assert.Equal(LightShape.Strip, LightLayout.Create(devices[^1]).Parts[0].Shape);
    }

    [Fact]
    public void Presence_is_the_original_message_and_carries_no_speed()
    {
        var (hub, sender) = Hub();
        _ = hub.Address;
        sender.Sent.Clear();
        hub.SendPresence();
        Assert.Equal(4, sender.Sent.Count);
        Assert.Equal([0x10, 0, 8, 0xFF, 18, 20, 0, 0, 0, 0, 0, 0, 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF], sender.Sent[0][..18]);
        var data = WirelessProtocol.Presence(Master, new DateTime(2026, 12, 24, 13, 14, 15));
        Assert.Equal([0x07, 0xEA, 12, 24, 13, 14, 15], data[46..53]);
        Assert.All(data[14..46].Concat(data[53..]), b => Assert.Equal(0, b));
    }

    [Fact]
    public void Heat_alarm_is_off_by_default_and_does_not_flicker()
    {
        var (alarm, start, changes) = (new HeatAlarm(), new DateTime(2026, 1, 1), new List<bool>());
        alarm.Changed += changes.Add;
        var settings = new Settings();
        void At(double second, double? cpu, double? gpu = 50) => alarm.Update(settings, new Reading { CpuTemperature = cpu, GpuTemperature = gpu }, start.AddSeconds(second));
        for (var s = 0; s < 10; s++) At(s, 99);
        Assert.Empty(changes); // off until the user turns it on
        settings.EmergencyMode = true;
        At(20, 60); At(21, 95); At(22, 60); At(23, 95); At(25, 95);
        Assert.False(alarm.IsActive); // short peaks do not count
        At(26, 95);
        Assert.True(alarm.IsActive);
        Assert.Contains("CPU 95", alarm.Reason);
        At(27, 88); At(60, 88);
        Assert.True(alarm.IsActive); // not 5 degrees cooler yet
        At(61, 80); At(70, 80);
        Assert.True(alarm.IsActive);
        At(71, 80);
        Assert.False(alarm.IsActive);
        At(80, null, 86); At(83, null, 86);
        Assert.True(alarm.IsActive); // the graphics card alone, without a CPU reading
        settings.EmergencyMode = false;
        At(84, 99, 99);
        Assert.Equal([true, false, true, false], changes);
        alarm.Test(start.AddSeconds(90));
        At(91, 40); At(101, 40);
        Assert.Equal([true, false, true, false, true, false], changes);
    }

    [Fact]
    public void Alarm_lights_are_blue_and_red_and_flash_less_than_three_times_a_second()
    {
        var period = LightEffects.Period(HeatAlarm.Look);
        var frames = Enumerable.Range(0, 400).Select(i => LightEffects.Frame(HeatAlarm.Look, i / 400.0, 24)).ToList();
        Assert.Equal([0u, 0x0020FFu, 0xFF0000u], frames.SelectMany(f => f).Distinct().Order());
        var flashes = frames.Zip(frames.Skip(1)).Count(p => p.First.All(c => c == 0) && p.Second.Any(c => c != 0)) + 1;
        Assert.InRange(flashes / period, 1, 3);
    }

    [Fact]
    public void Profiles_are_assigned_only_to_the_chosen_fans()
    {
        var settings = new Settings();
        Assert.Empty(settings.WirelessProfiles);
        settings.Assign(["A", "B"], "Standard");
        settings.Assign(["B"], "Full Speed");
        settings.Assign(["A"], null);
        Assert.Equal(new Dictionary<string, string> { ["B"] = "Full Speed" }, settings.WirelessProfiles);
        settings.Assign(["A", "B"], "Quiet");
        Assert.Equal(["Quiet", "Quiet"], settings.WirelessProfiles.Values);
    }

    /// <summary>Reader for the tinyuz format, to check the writer.</summary>
    private static byte[] Unpack(byte[] code)
    {
        var output = new List<byte>();
        int at = 4, types = 0, left = 0, back = 1;
        var data = false;
        int Bit() { if (left == 0) { types = code[at++]; left = 8; } var b = types & 1; types >>= 1; left--; return b; }
        int Number(int group) { for (var v = 0; ; v++) { var low = 0; for (var i = 0; i < group; i++) low |= Bit() << i; v = (v << group) + low; if (Bit() == 0) return v; } }
        while (true)
        {
            if (Bit() == 1) { output.Add(code[at++]); data = true; continue; }
            var length = Number(1);
            int distance;
            if (data && Bit() == 1) distance = back;
            else
            {
                distance = code[at++];
                if (distance >= 128) distance = (distance & 127 | Number(2) << 7) + 128;
                if (distance > 2687) length++;
            }
            data = false;
            if (distance == 0) { Assert.Equal(3, length); Assert.Equal(code.Length, at); return [.. output]; }
            back = distance;
            Assert.True(distance <= BitConverter.ToInt32(code));
            for (var i = 0; i < length + 2; i++) output.Add(output[^distance]);
        }
    }

    [Fact]
    public void Compression_round_trips()
    {
        var random = new Random(3);
        for (var size = 0; size < 9000; size = size * 2 + 1)
        {
            var noise = new byte[size];
            random.NextBytes(noise);
            Assert.Equal(noise, Unpack(TinyUz.Compress(noise)));
            var few = noise.Select(b => (byte)(b % 3)).ToArray();
            Assert.Equal(few, Unpack(TinyUz.Compress(few)));
        }
        Assert.Equal(new byte[] { 3, 0, 0, 0, 0xb7, 1, 2, 3, 0x87, 3, 1, 0 }, TinyUz.Compress([.. Enumerable.Repeat(new byte[] { 1, 2, 3 }, 10).SelectMany(b => b)])); // same as L-Connect's own library
    }

    [Fact]
    public void Every_effect_loops_and_fits_the_receiver()
    {
        foreach (var effect in Enum.GetValues<LightEffect>())
        {
            var look = new LightLook(effect, [0xFF0000, 0x00FF00, 0x0000FF, 0xFFFFFF], 0);
            var light = WirelessLight.Create(look, 208, 5);
            log.WriteLine($"FRAMES {effect} {light.Frames} {light.Interval:F0}ms {light.Data.Length}b | " + string.Join(" ", new[] { 78, 120, 132, 160 }.Select(n => WirelessLight.Create(look with { Speed = 50 }, n, 5)).Select(l => $"{l.LedCount}:{l.Frames}/{l.Interval:F0}ms")));
            Assert.True(light.Data.Length <= WirelessLight.MaxData, $"{effect}: {light.Data.Length}");
            Assert.True(light.Frames == 1 || light.Frames >= 20, $"{effect}: {light.Frames} frames");
            Assert.Equal(light.Frames * 208 * 3, Unpack(light.Data).Length);
            var lit = Enumerable.Range(0, 100).Any(t => LightEffects.Frame(look, t / 100.0, 60).Any(c => c != 0));
            Assert.Equal(effect != LightEffect.Off, lit);
        }
    }

    [Fact]
    public void Lights_go_only_to_own_devices()
    {
        var (hub, sender) = Hub(Record(9, Master, 255, 0, 0), Record(1, "010203040506", 0, 3, 100), Record(3, Master, 0, 3, 100));
        var all = hub.List()!;
        var light = new WirelessLight(0x01020304, 120, 1, 1000.5, new byte[230]);
        Assert.Throws<ArgumentException>(() => hub.SetLight(all[1], light));
        Assert.Throws<ArgumentException>(() => hub.SetLight(all[2], light with { LedCount = 60 }));
        sender.Sent.Clear();
        hub.SetLight(all[2], light);
        Assert.Equal((4 + 2) * 4, sender.Sent.Count); // the description four times, then two pieces
        Assert.Equal([0x10, 0, 8, 3, 18, 32, 3, 0, 0, 0, 0, 0, 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF, 1, 2, 3, 4, 0, 3, 0, 0, 0, 230, 0, 0, 1, 120, 0, 0, 0, 0, 3, 232, 50], sender.Sent[0][..39]);
        Assert.Equal(1, sender.Sent[16][22]);
    }

    [Fact]
    public void Screen_lights_use_three_packets()
    {
        var packets = LightingService.ScreenPackets([.. Enumerable.Repeat(0x112233u, 60)]).ToList();
        Assert.Equal([0, 20, 40], packets.Select(p => (int)p[1]));
        Assert.Equal([0x11, 40, 0, 0, 0x11, 0x22, 0x33], packets[2][..7]);
        Assert.Equal(0x33, packets[2][63]);
    }

    /// <summary>The HydroShift II takes pump commands on the same channel, so the program must not know them.</summary>
    [Fact]
    public void Screen_commands_never_reach_the_pump() =>
        Assert.DoesNotContain(Enum.GetValues<LcdCommand>(), c => (byte)c is >= 0x60 and <= 0x62 or >= 0xF9 and <= 0xFC);

    [Fact]
    public void Old_screen_settings_are_kept()
    {
        var read = System.Text.Json.JsonSerializer.Deserialize<Settings>("""{"ScreenBrightness":30,"ScreenRotated180":true,"ScreenTheme":"x"}""")!;
        var again = System.Text.Json.JsonSerializer.Deserialize<Settings>(System.Text.Json.JsonSerializer.Serialize(read))!;
        Assert.Equal((30, 180, "x"), (again.UniversalScreen.Brightness, again.UniversalScreen.Turn, again.UniversalScreen.Theme));
        Assert.Equal(80, again.HydroShift.Brightness);
    }

    [Fact]
    public void Closing_and_screens_keep_the_old_behaviour_until_the_user_chooses()
    {
        var old = Settings.Read("""{"HydroShift":{"Brightness":80}}""");
        Assert.False(old.KeepInTray);
        Assert.Null(old.HydroShift.Playing);
        old.HydroShift.Playing = ScreenSource.Picture;
        Assert.Equal(ScreenSource.Picture, Settings.Read(System.Text.Json.JsonSerializer.Serialize(old)).HydroShift.Playing);
    }

    [Fact]
    public void Portuguese_profile_names_are_renamed_and_keep_their_fans()
    {
        var settings = Settings.Read("""{"FanProfiles":[{"Name":"Normal","Points":[[0,35],[90,100]]},{"Name":"M\u00E1ximo","Fixed":true}],"WirelessProfiles":{"AA":"Normal"}}""");
        Assert.Equal(["Standard", "Full Speed"], settings.FanProfiles.Select(p => p.Name));
        Assert.Equal("Standard", settings.WirelessProfiles["AA"]);
    }

    /// <summary>Two frames, red and half transparent blue, each 0.2 s: the shortest GIF worth repeating.</summary>
    [Fact]
    public async Task Animated_gif_becomes_a_video_for_the_round_screen()
    {
        if (PanelVideo.FFmpeg() is not { } ffmpeg) return;
        var gif = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.gif");
        string? movie = null, stream = null;
        try
        {
            using (var make = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ffmpeg, $"-loglevel error -f lavfi -i testsrc=size=200x100:rate=5:duration=0.4 \"{gif}\"") { CreateNoWindow = true })!) await make.WaitForExitAsync();
            Assert.True(PanelVideo.IsAnimated(gif));
            movie = await PanelVideo.ImportAsync(ScreenModel.HydroShift, gif);
            (stream, var rate) = await PanelVideo.PrepareAsync(ScreenModel.HydroShift, movie, null, false, 90);
            var info = H264Info.Read(stream)!;
            Assert.Equal((480, 480, (byte)30), (info.Width, info.Height, rate));
            // Repeated to at least 4 seconds: 120 pictures.
            var bytes = File.ReadAllBytes(stream);
            var pictures = Enumerable.Range(0, bytes.Length - 4).Count(i => bytes[i] == 0 && bytes[i + 1] == 0 && bytes[i + 2] == 1 && (bytes[i + 3] & 31) is 1 or 5 && (bytes[i + 4] & 0x80) != 0);
            Assert.InRange(pictures, 115, 130);
        }
        finally { foreach (var f in new[] { gif, movie, stream }) if (f is not null) File.Delete(f); }
    }

    [Fact]
    public void An_administrator_never_runs_ffmpeg_from_a_folder_of_the_user()
    {
        var path = Environment.GetEnvironmentVariable("PATH")!.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(f => f.Trim('"')).ToList();
        var user = PanelVideo.FFmpegFolders(false).ToList();
        Assert.Contains(FFmpegSetup.UserFolder, user);
        Assert.Subset(user.ToHashSet(), path.ToHashSet());
        Assert.Equal([Path.Combine(AppContext.BaseDirectory, "ffmpeg"), AppContext.BaseDirectory, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Lian-Li\L-Connect 3\x64")], PanelVideo.FFmpegFolders(true));
    }

    [Fact]
    public void Files_of_an_older_version_move_without_replacing_anything()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string old = Path.Combine(root, "old"), now = Path.Combine(root, "new");
        void Put(string file, string text) { Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.WriteAllText(file, text); }
        try
        {
            Put(Path.Combine(old, "settings.json"), "old");
            Put(Path.Combine(old, "fonts", "a.ttf"), "a");
            AppFolder.Merge(old, now);
            Assert.False(Directory.Exists(old));
            Assert.Equal("old", File.ReadAllText(Path.Combine(now, "settings.json")));

            Put(Path.Combine(old, "settings.json"), "older");
            Put(Path.Combine(old, "fonts", "b.ttf"), "b");
            Put(Path.Combine(old, "log.txt"), "open");
            using (File.Open(Path.Combine(old, "log.txt"), FileMode.Open, FileAccess.Read, FileShare.Read)) AppFolder.Merge(old, now);
            Assert.Equal("old", File.ReadAllText(Path.Combine(now, "settings.json")));
            Assert.Equal("older", File.ReadAllText(Path.Combine(old, "settings.json"))); // kept, not lost
            Assert.Equal(["a", "b"], Directory.GetFiles(Path.Combine(now, "fonts")).Order().Select(File.ReadAllText));
            Assert.Equal("open", File.ReadAllText(Path.Combine(now, "log.txt")));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Settings_follow_the_files_to_the_new_folder()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var json = System.Text.Json.JsonSerializer.Serialize(new { HydroShift = new { Theme = local + @"\LConnectClone\l-connect\x\a.template", Image = @"C:\Pictures\LConnectClone\a.gif" } });
        var screen = Settings.Read(json).HydroShift;
        Assert.Equal(local + @"\L-Advanced-Connect\l-connect\x\a.template", screen.Theme);
        Assert.Equal(@"C:\Pictures\LConnectClone\a.gif", screen.Image);
    }

    [Theory]
    [InlineData("S-1-5-21-1", true, true, true)]    // old name
    [InlineData(@"PC\ana", false, false, true)]     // the file is gone
    [InlineData("S-1-5-21-1", false, true, false)]  // in order
    [InlineData("S-1-5-21-2", true, false, false)]  // of another user
    public void Only_an_outdated_logon_task_of_this_user_is_repaired(string owner, bool oldName, bool exists, bool expected) =>
        Assert.Equal(expected, LogonTask.IsOutdated("\r\n" + LogonTask.Xml(owner, @"C:\x.exe"), oldName, "S-1-5-21-1", @"pc\Ana", _ => exists));

    [Fact]
    public void Logon_task_is_valid_xml_even_with_odd_paths()
    {
        var task = System.Xml.Linq.XDocument.Parse(LogonTask.Xml("S-1-5-21-1", @"C:\A & B\x.exe"));
        Assert.Contains(task.Descendants(), e => e.Name.LocalName == "Command" && e.Value == @"C:\A & B\x.exe");
    }

    [Fact]
    public void Copied_themes_are_used_when_the_originals_are_gone()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string first = Path.Combine(root, "a"), copy = Path.Combine(root, "b");
        try
        {
            foreach (var (folder, name) in new[] { (first, "1"), (copy, "1"), (copy, "2") })
            {
                Directory.CreateDirectory(Path.Combine(folder, "template"));
                File.WriteAllText(Path.Combine(folder, "template", name + ".template"), "");
            }
            Assert.Equal([Path.Combine(first, "video"), Path.Combine(copy, "video")], ThemeLibrary.Originals(first, copy).Select(e => e.VideoFolder));
            Directory.Delete(first, true);
            Assert.Equal(2, ThemeLibrary.Originals(first, copy).Count());
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Fans_follow_the_rules_of_the_linux_program()
    {
        var (hub, _) = Hub(Record(1, Master, 0, 3, 100), Record(2, Master, 10, 3, 100));
        var devices = hub.List()!;
        var profile = new FanProfile { Points = [[0, 0], [100, 100]] };
        Reading At(double? cpu, long at, double? gpu = null) => new() { CpuTemperature = cpu, GpuTemperature = gpu, At = at };
        var fan = new FanControl(devices[0]);
        Assert.Equal(127, fan.Next(profile, At(50, 0), 0));
        Assert.Equal(127, fan.Next(profile, At(52, 1000), 1000)); // smoothed to 50.6: too small a change
        Assert.Equal(136, fan.Next(profile, At(60, 2000), 2000)); // smoothed to 53.42
        fan = new FanControl(devices[1]);
        Assert.Equal(127, fan.Next(profile, At(50, 0), 0));
        Assert.Equal(153, fan.Next(profile, At(60, 1000, 40), 1000)); // radiator: no smoothing
        Assert.Equal(178, fan.Next(profile, At(60, 2000, 70), 2000)); // the hottest
        Assert.Equal((178, false), (fan.Next(profile, At(null, 6999, 70), 6999), fan.IsFallback));
        Assert.Equal((255, true), (fan.Next(profile, At(null, 7000, 70), 7000), fan.IsFallback));
        Assert.Equal((255, true), (fan.Next(profile, At(50, 1000), 9000), fan.IsFallback)); // an old reading
        Assert.Equal((127, false), (fan.Next(profile, At(50, 9500), 9500), fan.IsFallback));
        Assert.Equal((255, true), (new FanControl(devices[0]).Next(profile, new Reading { CpuLoad = 10 }, Environment.TickCount64), true));
    }

    [Theory]
    [InlineData("000000016764001facb60f01e36022000003000200000300781e3065c0", 480, 1920, 30)]
    [InlineData("0000000167640020acb60f01e3602d40404050000003001000000780f1832e", 480, 1920, 60)]
    [InlineData("00000001091000000001" + "6742c01fda01e03da6a021a048000003000800000301e078c195", 1920, 480, 30)]
    public void Video_size_and_rate_are_read(string start, int width, int height, double rate) =>
        Assert.Equal(new H264Info(width, height, rate), H264Info.Read(Convert.FromHexString(start)));

    [Fact]
    public void Video_filters_turn_each_case()
    {
        Assert.Equal((IEnumerable<string?>)[null, "hflip,vflip", "transpose=1", "transpose=2", null], new string?[] { PanelVideo.Filter(true, true, 0), PanelVideo.Filter(false, false, 180),
            PanelVideo.Filter(false, true, 0), PanelVideo.Filter(false, true, 180), PanelVideo.Filter(false, false, 0) });
    }

    [Theory]
    [InlineData(@"C:\Users\x\video.mp4", "video.mp4")]
    [InlineData("../../etc/a.h264", "a.h264")]
    [InlineData("..", null)]
    [InlineData("", null)]
    public void Only_the_file_name_of_a_path_is_used(string path, string? expected) => Assert.Equal(expected, ThemeFile.FileName(path));

    [Fact]
    public void Bad_zips_leave_nothing_behind()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string Zip(string name, params string[] entries)
            {
                var path = Path.Combine(folder, name);
                using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
                foreach (var entry in entries) using (var s = zip.CreateEntry(entry).Open()) s.Write("lixo"u8);
                return path;
            }
            var themes = Path.Combine(folder, "themes");
            Assert.Throws<IOException>(() => ThemeLibrary.Import(ScreenModel.Universal, Zip("a.zip", "sub/x.template", "../y.template"), themes)); // nothing at the root
            Assert.Throws<IOException>(() => ThemeLibrary.Import(ScreenModel.Universal, Zip("b.zip", "x.template"), themes)); // not a theme
            var plain = Path.Combine(folder, "c.zip");
            File.WriteAllText(plain, "lixo");
            Assert.Throws<IOException>(() => ThemeLibrary.Import(ScreenModel.Universal, plain, themes));
            Assert.Empty(Directory.EnumerateFileSystemEntries(themes));
        }
        finally { Directory.Delete(folder, true); }
    }
}
