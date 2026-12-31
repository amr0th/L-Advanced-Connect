using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;

namespace LConnectClone.Core;

/// <summary>Downloads ffmpeg, which converts the videos and animated GIFs of the screens. Always the same version, checked before it is used.</summary>
public static class FFmpegSetup
{
    public const string Address = "https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-essentials_build.zip";
    /// <summary>Also published by the author, at the address on gyan.dev with ".sha256" at the end.</summary>
    public const string Sha256 = "b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd";
    public const int Megabytes = 119;

    /// <summary>Where it goes when the program may not write to its own folder.</summary>
    public static readonly string UserFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LConnectClone", "ffmpeg");
    /// <summary>Raised on a worker thread.</summary>
    public static event Action? Installed;

    /// <param name="progress">From 0 to 1.</param>
    public static async Task InstallAsync(IProgress<double> progress, CancellationToken stop)
    {
        await InstallAsync(new HttpClientHandler(), Sha256, ChooseFolder(), progress, stop);
        Installed?.Invoke();
    }

    /// <summary>The program's own folder is protected by Windows, so it comes first.</summary>
    private static string ChooseFolder()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "ffmpeg");
        try
        {
            Directory.CreateDirectory(folder);
            using (File.Create(Path.Combine(folder, "write.tmp"), 1, FileOptions.DeleteOnClose)) { }
            return folder;
        }
        catch (Exception e) when ((e is UnauthorizedAccessException or IOException) && !Administrator.IsActive) { return UserFolder; } // an administrator would not use it from there
    }

    public static async Task InstallAsync(HttpMessageHandler source, string sha256, string folder, IProgress<double> progress, CancellationToken stop)
    {
        var zip = Path.Combine(folder, "download.tmp");
        try
        {
            Directory.CreateDirectory(folder);
            await using var file = new FileStream(zip, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16, true);
            var found = await DownloadAsync(source, file, progress, stop);
            if (!found.Equals(sha256, StringComparison.OrdinalIgnoreCase)) throw new IOException("The download is damaged or is not the expected file, so it was not installed.");
            file.Position = 0;
            await Task.Run(() => Extract(file, folder), stop);
        }
        catch (Exception e) when (e is HttpRequestException or UnauthorizedAccessException or InvalidDataException) { throw new IOException("FFmpeg could not be installed: " + e.Message, e); }
        finally
        {
            try { File.Delete(zip); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static async Task<string> DownloadAsync(HttpMessageHandler source, Stream file, IProgress<double> progress, CancellationToken stop)
    {
        using var client = new HttpClient(source) { Timeout = Timeout.InfiniteTimeSpan };
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        // A slow connection may take long, but not stand still.
        using var silence = CancellationTokenSource.CreateLinkedTokenSource(stop);
        silence.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            using var response = await client.GetAsync(Address, HttpCompletionOption.ResponseHeadersRead, silence.Token);
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength;
            await using var stream = await response.Content.ReadAsStreamAsync(silence.Token);
            var part = new byte[1 << 17];
            var (done, shown) = (0L, 0);
            for (int count; (count = await stream.ReadAsync(part, silence.Token)) > 0;)
            {
                silence.CancelAfter(TimeSpan.FromSeconds(30));
                hash.AppendData(part, 0, count);
                await file.WriteAsync(part.AsMemory(0, count), stop);
                done += count;
                if (total > 0 && (int)(done * 100 / total) is var percent && percent != shown) progress.Report((shown = percent) / 100.0);
            }
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { throw new IOException("The download stopped answering. Try again later."); }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void Extract(Stream file, string folder)
    {
        using var zip = new ZipArchive(file, ZipArchiveMode.Read, true);
        // ffmpeg.exe last: when it is there, the rest is too.
        foreach (var name in (string[])["LICENSE", "README.txt", "ffmpeg.exe"])
        {
            var entry = zip.Entries.FirstOrDefault(e => e.Name == name) ?? throw new IOException($"The download has no {name}.");
            var temporary = Path.Combine(folder, name + ".tmp");
            entry.ExtractToFile(temporary, true);
            File.Move(temporary, Path.Combine(folder, name), true);
        }
    }
}
