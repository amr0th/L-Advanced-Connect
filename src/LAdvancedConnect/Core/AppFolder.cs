namespace LAdvancedConnect.Core;

/// <summary>Settings, themes, fonts and the log, in %LOCALAPPDATA%.</summary>
public static class AppFolder
{
    private static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public static readonly string Path = System.IO.Path.Combine(Local, "L-Advanced-Connect");
    /// <summary>The folder until version 0.8.0.</summary>
    private static readonly string OldPath = System.IO.Path.Combine(Local, "LConnectClone");

    /// <summary>Brings the files of an older version. Only when no other copy is open, and before the settings are read.</summary>
    public static void TakeOver() => Merge(OldPath, Path);

    /// <summary>Moves what the new folder does not have yet. Nothing is replaced, and what cannot be moved now stays for the next start.</summary>
    public static void Merge(string from, string to)
    {
        if (!Directory.Exists(from)) return;
        try
        {
            if (!Directory.Exists(to))
                try { Directory.Move(from, to); return; }
                catch (IOException) { Directory.CreateDirectory(to); } // a file is open; the others can still go
            foreach (var file in Directory.GetFiles(from))
            {
                var target = System.IO.Path.Combine(to, System.IO.Path.GetFileName(file));
                if (File.Exists(target)) continue;
                try { File.Move(file, target); }
                catch (IOException) { try { File.Copy(file, target); } catch (IOException) { } }
            }
            foreach (var folder in Directory.GetDirectories(from)) Merge(folder, System.IO.Path.Combine(to, System.IO.Path.GetFileName(folder)));
            if (!Directory.EnumerateFileSystemEntries(from).Any()) Directory.Delete(from);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The new place of a file that the settings remember in the old folder.</summary>
    public static string? Moved(string? file) =>
        file is not null && file.StartsWith(OldPath + @"\", StringComparison.OrdinalIgnoreCase) ? Path + file[OldPath.Length..] : file;
}
