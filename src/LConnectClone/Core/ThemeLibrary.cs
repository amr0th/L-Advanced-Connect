using System.IO.Compression;

namespace LConnectClone.Core;

/// <param name="VideoFolder">Where the theme's video is, when it has one.</param>
public sealed record ThemeEntry(string Path, string VideoFolder, bool Imported);

public static class ThemeLibrary
{
    private const long MaxVideo = 1L << 30;
    private const string TemplateName = "theme.template";
    private static readonly string[] VideoTypes = [".h264", ".mp4", ".mov", ".mkv", ".avi", ".wmv", ".webm"];
    private static string Imported(ScreenModel model) => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LConnectClone", model.ImportFolder);
    /// <summary>Themes of the local L-Connect 3. Only read, never changed.</summary>
    private static string LConnect(ScreenModel model) => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Lian-Li\L-Connect 3", model.ThemeFolder);

    /// <summary>Optional copy of those themes, so that they remain when L-Connect 3 is removed.</summary>
    private static string Kept(ScreenModel model) => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"LConnectClone\l-connect", model.ThemeFolder);

    /// <summary>Themes of several folders. The first folder that has a name wins.</summary>
    public static IEnumerable<ThemeEntry> Originals(params string[] folders) => folders
        .Where(f => Directory.Exists(System.IO.Path.Combine(f, "template")))
        .SelectMany(f => Directory.EnumerateFiles(System.IO.Path.Combine(f, "template"), "*.template").Select(t => new ThemeEntry(t, System.IO.Path.Combine(f, "video"), false)))
        .DistinctBy(e => System.IO.Path.GetFileName(e.Path).ToLowerInvariant())
        .OrderBy(e => System.IO.Path.GetFileName(e.Path));

    public static IReadOnlyList<ThemeEntry> List(ScreenModel model)
    {
        var folder = Imported(model);
        IEnumerable<ThemeEntry> imported = Directory.Exists(folder)
            ? Directory.EnumerateDirectories(folder).Select(d => new ThemeEntry(System.IO.Path.Combine(d, TemplateName), d, true)).Where(e => File.Exists(e.Path)) : [];
        return [.. imported, .. Originals(LConnect(model), Kept(model))];
    }

    /// <summary>
    /// Imports a ZIP exported by L-Connect: one ".template" and, if the theme has one, its video. As in L-Connect only the
    /// files at the root count. Names inside the ZIP never decide where anything is written.
    /// </summary>
    public static ThemeEntry Import(ScreenModel model, string zipPath, string? folder = null)
    {
        folder ??= Imported(model);
        var target = System.IO.Path.Combine(folder, Guid.NewGuid().ToString("N"));
        var work = target + ".tmp";
        Directory.CreateDirectory(work);
        try
        {
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                var root = zip.Entries.Where(e => e.Name.Length > 0 && e.FullName == e.Name).ToList();
                var template = root.FirstOrDefault(e => e.Name.EndsWith(".template", StringComparison.OrdinalIgnoreCase)) ?? throw new IOException("The ZIP has no theme (.template).");
                var path = System.IO.Path.Combine(work, TemplateName);
                Extract(template, path, ThemeFile.MaxBytes);
                var theme = ThemeFile.Load(path);
                if (!model.Accepts(theme)) throw new IOException($"This theme is for another screen ({theme.Width}×{theme.Height}).");
                if (theme.VideoName is { } name)
                {
                    var stem = System.IO.Path.GetFileNameWithoutExtension(name);
                    var videos = root.Where(e => VideoTypes.Contains(System.IO.Path.GetExtension(e.Name).ToLowerInvariant())
                        && System.IO.Path.GetFileNameWithoutExtension(e.Name).Equals(stem, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (videos.Count == 0) throw new IOException($"The theme's video ({name}) is missing from the ZIP.");
                    foreach (var video in videos) Extract(video, System.IO.Path.Combine(work, stem + System.IO.Path.GetExtension(video.Name).ToLowerInvariant()), MaxVideo);
                }
            }
            Directory.Move(work, target);
            return new ThemeEntry(System.IO.Path.Combine(target, TemplateName), target, true);
        }
        catch (InvalidDataException e) { throw new IOException("The file is not a valid ZIP.", e); }
        finally { if (Directory.Exists(work)) Directory.Delete(work, true); }
    }

    /// <summary>The size stated in a ZIP can lie, so what is written is counted.</summary>
    private static void Extract(ZipArchiveEntry entry, string path, long limit)
    {
        using var source = entry.Open();
        using var target = new FileStream(path, FileMode.CreateNew);
        var buffer = new byte[81920];
        long total = 0;
        for (int read; (read = source.Read(buffer)) > 0; target.Write(buffer, 0, read))
            if ((total += read) > limit) throw new IOException($"{entry.Name} is too large.");
    }

    public static void Remove(ThemeEntry entry)
    {
        if (entry.Imported) Directory.Delete(entry.VideoFolder, true);
    }

    /// <summary>The theme's video files: the original to preview and convert, and the raw stream the screen plays.</summary>
    public static (string? Original, string? Raw) Video(ThemeFile theme, ThemeEntry entry)
    {
        if (theme.VideoName is null || !Directory.Exists(entry.VideoFolder)) return (null, null);
        // L-Connect keeps the videos of themes it converted itself in "temp".
        string[] folders = entry.Imported ? [entry.VideoFolder] : [entry.VideoFolder, System.IO.Path.Combine(entry.VideoFolder, @"..\temp")];
        string? Find(string type) => folders.Select(f => System.IO.Path.GetFullPath(System.IO.Path.Combine(f, System.IO.Path.ChangeExtension(theme.VideoName, type)))).FirstOrDefault(File.Exists);
        return (VideoTypes.Where(t => t != ".h264").Select(Find).FirstOrDefault(p => p is not null), Find(".h264"));
    }
}
