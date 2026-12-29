namespace LConnectClone.Core;

/// <summary>Short record of what failed, in %LOCALAPPDATA%\LConnectClone\log.txt.</summary>
public static class Log
{
    private static readonly string FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LConnectClone", "log.txt");
    private static readonly object Gate = new();
    private static readonly LogLimit Limit = new();

    public static void Write(string text)
    {
        lock (Gate)
            try
            {
                var options = Settings.Current;
                if (!options.LogOn || !Limit.Allows(Environment.TickCount64, options.LogLines, out var isLast)) return;
                if (isLast) text += " (Too many lines: the next ones are left out for a while.)";
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}{Environment.NewLine}";
                Trim(FilePath, Math.Clamp(options.LogKilobytes, 16, 4096) << 10, line.Length);
                File.AppendAllText(FilePath, line);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>A full file keeps its newest half, so it is not written again for every line.</summary>
    public static void Trim(string path, int most, int coming)
    {
        if (!File.Exists(path) || new FileInfo(path).Length + coming <= most) return;
        var data = File.ReadAllBytes(path);
        var from = Array.IndexOf(data, (byte)'\n', Math.Max(0, data.Length - most / 2)) + 1;
        File.WriteAllBytes(path, from > 0 ? data[from..] : []);
    }
}

/// <summary>However often something fails, the disk gets only so many lines in ten minutes.</summary>
public sealed class LogLimit
{
    public const int Window = 10 * 60_000;
    private long? start;
    private int count;

    public bool Allows(long now, int most, out bool isLast)
    {
        if (start is null || now - start >= Window) (start, count) = (now, 0);
        isLast = ++count == most;
        return count <= most;
    }
}
