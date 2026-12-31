using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LAdvancedConnect.Core;
using Xunit;

namespace LAdvancedConnect.Tests;

public class CoreTests
{
    private sealed class FakePipe : IBulkPipe
    {
        public readonly List<byte[]> Plain = [];
        public readonly Queue<byte[]> Replies = new();
        public bool Silent;

        public void Write(byte[] data)
        {
            using var des = DES.Create();
            var key = "slv3tuzx"u8.ToArray();
            des.Key = key;
            var plain = des.DecryptCbc(data.AsSpan(0, 504), key, PaddingMode.PKCS7);
            Plain.Add([.. plain[..12], .. data[512..]]);
            if (Silent) return;
            var reply = new byte[512];
            reply[0] = plain[0];
            if (plain[0] == 0x0A) "fw-1"u8.CopyTo(reply.AsSpan(8));
            Replies.Enqueue(reply);
            Replies.Enqueue([]); // the real screen sends an empty packet too
        }

        public int? Read(byte[] buffer, TimeSpan timeout)
        {
            if (!Replies.TryDequeue(out var reply)) return null;
            reply.CopyTo(buffer, 0);
            return reply.Length;
        }

        public void Dispose() { }
    }

    [Fact]
    public void Header_matches_LConnect_byte_for_byte() =>
        Assert.Equal(File.ReadAllBytes("pushjpg_header.bin"), LcdProtocol.Header(LcdCommand.PushJpg, 123_456_789, [0, 0, 0x75, 0x31]));

    [Fact]
    public void First_frame_clears_the_screen_once()
    {
        var pipe = new FakePipe();
        var panel = new LcdPanel(pipe, [1, 2]);
        panel.ShowJpeg([9, 8, 7]);
        panel.ShowJpeg([9, 8, 7]);
        Assert.Equal([0x7B, 0x34, 0x66, 0x65, 0x65], pipe.Plain.Select(p => p[0]));
        Assert.Equal([0, 0, 0, 3, 9, 8, 7], pipe.Plain[^1][8..]);
    }

    [Fact]
    public void Firmware_skips_stale_and_empty_replies()
    {
        var pipe = new FakePipe();
        pipe.Replies.Enqueue([]);
        pipe.Replies.Enqueue([0x79, 0, 0]);
        Assert.Equal("fw-1", new LcdPanel(pipe, []).Firmware());
    }

    [Fact]
    public void Silent_screen_and_large_frames_fail()
    {
        Assert.Throws<IOException>(() => new LcdPanel(new FakePipe { Silent = true }, []).SetBrightness(50));
        var pipe = new FakePipe();
        Assert.Throws<ArgumentException>(() => new LcdPanel(pipe, []).ShowJpeg(new byte[LcdPanel.MaxJpeg + 1]));
        Assert.Empty(pipe.Plain);
    }

    [Fact]
    public void Panel_picture_is_portrait_and_fits_even_with_noise()
    {
        var noise = new byte[ScreenArt.Width * ScreenArt.Height * 4];
        new Random(1).NextBytes(noise);
        var source = BitmapSource.Create(ScreenArt.Width, ScreenArt.Height, 96, 96, PixelFormats.Bgr32, null, noise, ScreenArt.Width * 4);
        var jpeg = ScreenArt.ToPanelJpeg(source, 0);
        Assert.True(jpeg.Length <= LcdPanel.MaxJpeg, $"{jpeg.Length} bytes");
        var frame = BitmapDecoder.Create(new MemoryStream(jpeg), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        Assert.Equal((480, 1920), (frame.PixelWidth, frame.PixelHeight));
    }

    [Fact]
    public void Log_stops_after_too_many_lines_and_continues_later()
    {
        var limit = new LogLimit();
        var allowed = Enumerable.Range(0, 1000).Select(i => (Written: limit.Allows(i, 30, out var isLast), isLast)).ToList();
        Assert.Equal(30, allowed.Count(a => a.Written));
        Assert.Equal(29, Assert.Single(Enumerable.Range(0, 1000), i => allowed[i].isLast));
        Assert.True(limit.Allows(LogLimit.Window, 30, out _));
    }

    private sealed class FakeSite(byte[] body, System.Net.HttpStatusCode code = System.Net.HttpStatusCode.OK) : System.Net.Http.HttpMessageHandler
    {
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, CancellationToken stop) =>
            Task.FromResult(new System.Net.Http.HttpResponseMessage(code) { Content = new System.Net.Http.ByteArrayContent(body) });
    }

    [Fact]
    public async Task FFmpeg_is_installed_only_when_the_download_is_the_right_one()
    {
        var memory = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(memory, System.IO.Compression.ZipArchiveMode.Create, true))
            foreach (var name in new[] { "x/bin/ffmpeg.exe", "x/LICENSE", "x/README.txt" })
                using (var writer = new StreamWriter(zip.CreateEntry(name).Open())) writer.Write(name);
        var data = memory.ToArray();
        var hash = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        var folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Task Install(System.Net.Http.HttpMessageHandler site, string expected, CancellationToken stop = default) => FFmpegSetup.InstallAsync(site, expected, folder, new Progress<double>(), stop);
        try
        {
            await Assert.ThrowsAsync<IOException>(() => Install(new FakeSite(data), new string('0', 64)));
            await Assert.ThrowsAsync<IOException>(() => Install(new FakeSite(data, System.Net.HttpStatusCode.NotFound), hash));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Install(new FakeSite(data), hash, new CancellationToken(true)));
            Assert.Empty(Directory.GetFiles(folder)); // nothing is left behind
            await Install(new FakeSite(data), hash);
            Assert.Equal(["LICENSE", "README.txt", "ffmpeg.exe"], Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
            Assert.Equal("x/bin/ffmpeg.exe", File.ReadAllText(Path.Combine(folder, "ffmpeg.exe")));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void Full_log_keeps_its_newest_whole_lines()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(path, Enumerable.Range(0, 1000).Select(i => $"line {i:D4}"));
            var before = File.ReadAllText(path);
            Log.Trim(path, before.Length + 10, 10);
            Assert.Equal(before, File.ReadAllText(path)); // still fits
            Log.Trim(path, 4000, 10);
            var kept = File.ReadAllLines(path);
            Assert.True(new FileInfo(path).Length <= 2000);
            Assert.Equal("line 0999", kept[^1]);
            Assert.All(kept, l => Assert.Equal(9, l.Length));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task OpenRgb_devices_are_read_and_colours_sent()
    {
        static byte[] Text(string s) => [.. BitConverter.GetBytes((ushort)(s.Length + 1)), .. System.Text.Encoding.ASCII.GetBytes(s), 0];
        byte[] body = [.. BitConverter.GetBytes(5), .. Text("Teclado"), .. Text("v"), .. Text("d"), .. Text("1"), .. Text("s"), .. Text("l"),
            1, 0, .. new byte[4], .. Text("Direct"), .. new byte[48], 1, 0, .. new byte[4],
            1, 0, .. Text("Zona"), .. new byte[16], 12, 0, .. new byte[12],
            2, 0, .. Text("A"), .. new byte[4], .. Text("B"), .. new byte[4], 0, 0];
        byte[] data = [.. BitConverter.GetBytes(body.Length + 4), .. body];
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var server = Task.Run(() =>
        {
            using var stream = listener.AcceptTcpClient().GetStream();
            while (true)
            {
                var header = new byte[16];
                stream.ReadExactly(header);
                var payload = new byte[BitConverter.ToInt32(header, 12)];
                stream.ReadExactly(payload);
                var id = BitConverter.ToInt32(header, 8);
                if (id == 1050) return payload;
                byte[]? reply = id switch { 40 => BitConverter.GetBytes(6), 0 => BitConverter.GetBytes(1), 1 => data, _ => null };
                if (reply is null) continue;
                stream.Write([.. "ORGB"u8, 0, 0, 0, 0, 100, 0, 0, 0, 0, 0, 0, 0]); // a notice in between
                stream.Write([.. "ORGB"u8, .. header[4..12], .. BitConverter.GetBytes(reply.Length), .. reply]);
            }
        });
        using var client = new OpenRgbClient(((System.Net.IPEndPoint)listener.LocalEndpoint).Port);
        var device = Assert.Single(client.Devices());
        Assert.Equal(new LightDevice(0, "Teclado", LightKind.Keyboard, 2), device);
        client.SetColors(device, [0x112233, 0xFF0000]);
        var sent = await server.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal([14, 0, 0, 0, 2, 0, 0x11, 0x22, 0x33, 0, 0xFF, 0, 0, 0], sent);
        Assert.Throws<IOException>(() => OpenRgbClient.Parse(0, data[..40]));
    }

    [Fact]
    public void Light_effects_have_the_right_colours()
    {
        Assert.Equal([0xFF0000u, 0x00FF00u, 0x0000FFu], LightEffects.Render(new(LightEffect.Rainbow, []), 0, 3));
        Assert.Equal([0x7F0000u], LightEffects.Render(new(LightEffect.Fixed, [0xFF0000], 50, 50), 9, 1));
        Assert.Equal([0u], LightEffects.Render(new(LightEffect.Breathing, [0xFFFFFF], 100), 0, 1));
        Assert.Equal([0xFFFFFFu], LightEffects.Render(new(LightEffect.Breathing, [0xFFFFFF], 100), 0.5, 1));
    }

    [Fact]
    public void Fan_curve_interpolates_and_clamps()
    {
        var profile = new FanProfile { Points = [[30, 20], [50, 60], [90, 100]] };
        Assert.Equal([20, 40, 60, 100], new[] { 10.0, 40, 50, 95 }.Select(profile.SpeedAt));
    }

    [Theory]
    [InlineData(@"\\?\usb#vid_1cbe&pid_a088#1#{x}", DeviceKind.UniversalScreen)]
    [InlineData(@"\\?\usb#vid_1cbe&pid_a021#1#{x}", DeviceKind.HydroShift2)]
    public void Devices_are_recognised(string path, DeviceKind kind) => Assert.Equal(kind, Devices.Describe(path)?.Kind);
}
