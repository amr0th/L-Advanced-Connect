using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace LConnectClone.Core;

public sealed record H264Info(int Width, int Height, double? FrameRate)
{
    /// <summary>Reads the first sequence header (SPS) of a raw H.264 stream.</summary>
    public static H264Info? Read(ReadOnlySpan<byte> data)
    {
        for (var i = 0; i + 4 < data.Length; i++)
            if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1 && (data[i + 3] & 31) == 7)
                try { return new Bits(data.Slice(i + 4, Math.Min(256, data.Length - i - 4))).Sps(); }
                catch (IndexOutOfRangeException) { return null; }
        return null;
    }

    public static H264Info? Read(string path)
    {
        using var file = File.OpenRead(path);
        var start = new byte[4096];
        return Read(start.AsSpan(0, file.ReadAtLeast(start, start.Length, false)));
    }

    private sealed class Bits
    {
        private readonly List<byte> bytes = [];
        private int at;

        public Bits(ReadOnlySpan<byte> raw)
        {
            for (var i = 0; i < raw.Length; i++)
                if (!(i >= 2 && raw[i] == 3 && raw[i - 1] == 0 && raw[i - 2] == 0)) bytes.Add(raw[i]); // stuffing byte
        }

        private uint U(int count)
        {
            uint value = 0;
            for (; count > 0; count--, at++)
            {
                if (at / 8 >= bytes.Count) throw new IndexOutOfRangeException();
                value = value << 1 | (uint)(bytes[at / 8] >> (7 - at % 8) & 1);
            }
            return value;
        }

        private bool Flag() => U(1) == 1;
        private uint Ue()
        {
            var zeros = 0;
            while (!Flag()) if (++zeros > 31) throw new IndexOutOfRangeException();
            return (1u << zeros) - 1 + U(zeros);
        }
        private int Se() { var v = Ue(); return (int)(v % 2 == 1 ? v / 2 + 1 : -(v / 2)); }

        public H264Info? Sps()
        {
            var profile = U(8);
            U(16);
            Ue();
            uint chroma = 1;
            if (profile is 100 or 110 or 122 or 244 or 44 or 83 or 86 or 118 or 128)
            {
                chroma = Ue();
                if (chroma == 3) U(1);
                Ue(); Ue(); U(1);
                if (Flag())
                    for (var i = 0; i < (chroma == 3 ? 12 : 8); i++)
                        if (Flag())
                            for (int j = 0, last = 8, next = 8; j < (i < 6 ? 16 : 64); j++)
                            {
                                if (next != 0) next = (last + Se() + 256) % 256;
                                if (next != 0) last = next;
                            }
            }
            Ue();
            var order = Ue();
            if (order == 0) Ue();
            else if (order == 1) { U(1); Se(); Se(); for (var n = Ue(); n > 0; n--) Se(); }
            Ue(); U(1);
            int width = (int)(Ue() + 1) * 16, height = (int)(Ue() + 1) * 16;
            var frames = Flag();
            if (!frames) { height *= 2; U(1); }
            U(1);
            if (Flag())
            {
                int unitX = chroma is 1 or 2 ? 2 : 1, unitY = (chroma == 1 ? 2 : 1) * (frames ? 1 : 2);
                width -= (int)(Ue() + Ue()) * unitX;
                height -= (int)(Ue() + Ue()) * unitY;
            }
            double? rate = null;
            if (Flag())
            {
                if (Flag() && U(8) == 255) U(32);
                if (Flag()) U(1);
                if (Flag()) { U(4); if (Flag()) U(24); }
                if (Flag()) { Ue(); Ue(); }
                if (Flag())
                {
                    uint units = U(32), scale = U(32);
                    if (units > 0) rate = scale / (2.0 * units);
                }
            }
            return new H264Info(width, height, rate);
        }
    }
}

/// <summary>Gets a raw H.264 stream the panel can play: portrait, already turned.</summary>
public static class PanelVideo
{
    private static readonly string Cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LConnectClone", "video");

    /// <summary>The copy from <see cref="FFmpegSetup"/>, or one next to this program, on the PATH, or in the local L-Connect 3 installation.</summary>
    public static string? FFmpeg() => FFmpegFolders(Administrator.IsActive).Select(folder => Path.Combine(folder, "ffmpeg.exe")).FirstOrDefault(File.Exists);

    /// <summary>With administrator rights, only folders that need the same rights to write to:
    /// in the others, any program of the user could leave its own ffmpeg.exe and get those rights.</summary>
    public static IEnumerable<string> FFmpegFolders(bool administrator)
    {
        yield return Path.Combine(AppContext.BaseDirectory, "ffmpeg");
        yield return AppContext.BaseDirectory;
        if (!administrator)
        {
            yield return FFmpegSetup.UserFolder;
            foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)) yield return folder.Trim('"');
        }
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Lian-Li\L-Connect 3\x64");
    }

    /// <returns>The filter ffmpeg needs, or null when the file can be sent as it is.</returns>
    /// <param name="turned">The file is portrait already, although the theme is landscape.</param>
    /// <param name="turn">Extra degrees the user asked for.</param>
    public static string? Filter(bool turned, bool landscape, int turn) => (((landscape && !turned ? 90 : 0) + turn) % 360) switch
    {
        90 => "transpose=1",
        180 => "hflip,vflip",
        270 => "transpose=2",
        _ => null,
    };

    public static async Task<(string Path, byte FrameRate)> PrepareAsync(ScreenModel model, string? original, string? raw, bool landscape, int turn, CancellationToken stop = default)
    {
        var info = raw is null ? null : H264Info.Read(raw);
        var fits = info is not null && (info.Width, info.Height) == (model.PanelWidth, model.PanelHeight);
        if (turn == 0 && fits) return (raw!, Rate(info));

        var source = original ?? raw ?? throw new IOException("This theme's video is missing.");
        // A raw stream may be turned already; the original never is.
        var turned = original is null && fits;
        var filter = Filter(turned, landscape, turn);
        filter = (filter is null ? "" : filter + ",") + $"scale={model.PanelWidth}:{model.PanelHeight}";
        var file = new FileInfo(source);
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{source}|{file.Length}|{file.LastWriteTimeUtc.Ticks}|{filter}")))[..24];
        var result = Path.Combine(Cache, key + ".h264");
        if (!File.Exists(result))
            await ConvertAsync(["-i", source, "-an", "-vf", filter, "-c:v", "libx264", "-preset", "veryfast",
                "-crf", "20", "-maxrate", "8M", "-bufsize", "8M", "-bf", "0", "-g", "30", "-pix_fmt", "yuv420p", "-threads", "4", "-f", "h264"], result, stop);
        return (result, Rate(H264Info.Read(result)));
    }

    private static readonly string[] Movies = [".mp4", ".m4v", ".mov", ".mkv", ".webm", ".avi"];

    /// <summary>True for a video, and for a GIF with more than one frame.</summary>
    public static bool IsAnimated(string path) =>
        Movies.Contains(Path.GetExtension(path).ToLowerInvariant()) || GifDelays(path).Count > 1;

    /// <summary>How long each frame of a GIF stays, in seconds. Empty for other files.</summary>
    private static List<double> GifDelays(string path)
    {
        if (!Path.GetExtension(path).Equals(".gif", StringComparison.OrdinalIgnoreCase)) return [];
        try
        {
            using var gif = System.Drawing.Image.FromFile(path);
            var count = gif.GetFrameCount(System.Drawing.Imaging.FrameDimension.Time);
            var delays = gif.PropertyIdList.Contains(0x5100) ? gif.GetPropertyItem(0x5100)?.Value : null; // PropertyTagFrameDelay, in 1/100 s
            // Players and ffmpeg give 0.1 s to frames that ask for less than 0.02 s.
            return [.. Enumerable.Range(0, count).Select(i => delays?.Length >= (i + 1) * 4 && BitConverter.ToInt32(delays, i * 4) is >= 2 and var d ? d / 100.0 : 0.1)];
        }
        catch (Exception e) when (e is OutOfMemoryException or ArgumentException or System.Runtime.InteropServices.ExternalException) { throw new IOException("That picture could not be opened.", e); }
    }

    /// <summary>Makes an MP4 the size of the screen, cropped to fill it, from any video or animated GIF.</summary>
    public static async Task<string> ImportAsync(ScreenModel model, string path, CancellationToken stop = default)
    {
        var file = new FileInfo(path);
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"import1|{path}|{file.Length}|{file.LastWriteTimeUtc.Ticks}|{model.Width}x{model.Height}")))[..24];
        var result = Path.Combine(Cache, key + ".mp4");
        if (File.Exists(result)) return result;
        // A very short GIF is repeated, so that the screen does not start over many times a second.
        var seconds = GifDelays(path).Sum();
        var repeat = seconds > 0 ? (int)Math.Ceiling(4 / seconds) - 1 : 0;
        // Transparent parts become black.
        var filter = (seconds > 0 ? "format=gbrap,premultiply=inplace=1," : "") + $"fps=30,scale={model.Width}:{model.Height}:force_original_aspect_ratio=increase,crop={model.Width}:{model.Height},setsar=1";
        await ConvertAsync(["-stream_loop", $"{Math.Max(0, repeat)}", "-i", path, "-an", "-vf", filter, "-c:v", "libx264", "-preset", "veryfast", "-crf", "14", "-pix_fmt", "yuv420p", "-threads", "4", "-movflags", "+faststart", "-f", "mp4"], result, stop);
        return result;
    }

    /// <summary>Writes to a temporary name first, so an interrupted conversion is never taken for a finished one.</summary>
    private static async Task ConvertAsync(string[] arguments, string result, CancellationToken stop)
    {
        var ffmpeg = FFmpeg() ?? throw new IOException("This video must be converted and FFmpeg is not installed. You can install it in Settings.");
        Directory.CreateDirectory(Cache);
        var temporary = result + $".{Guid.NewGuid():N}.tmp";
        var start = new ProcessStartInfo(ffmpeg) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true };
        foreach (var argument in (string[])["-hide_banner", "-loglevel", "error", "-nostdin", "-y", .. arguments, temporary]) start.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(start)!;
            var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
            try { await process.WaitForExitAsync(stop); }
            catch (OperationCanceledException) { process.Kill(); process.WaitForExit(3000); throw; }
            if (process.ExitCode != 0) throw new IOException("ffmpeg could not convert the video: " + (await errors).Trim());
            File.Move(temporary, result, true);
        }
        catch (Win32Exception e) { throw new IOException("ffmpeg could not be started.", e); }
        finally { File.Delete(temporary); }
    }

    private static byte Rate(H264Info? info) => (byte)Math.Clamp(Math.Round(info?.FrameRate ?? 30), 1, 119);
}
