using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Xml;
using System.Xml.Linq;

namespace LAdvancedConnect.Core;

/// <summary>Scheduled task that opens the program, with administrator rights, when the user signs in.</summary>
public static class LogonTask
{
    /// <summary>The uninstaller deletes the task by this name.</summary>
    public const string Name = "L-Advanced-Connect";
    /// <summary>The name until version 0.7.2.</summary>
    private const string OldName = "L-Connect Advanced";

    public static bool Exists => Run("/Query", "/TN", Name) || Run("/Query", "/TN", OldName);

    public static bool Delete()
    {
        Run("/Delete", "/F", "/TN", Name);
        Run("/Delete", "/F", "/TN", OldName);
        return !Exists;
    }

    /// <summary>Makes a task of an older version open this program, whose file and task had other names. Needs administrator rights.</summary>
    public static void Repair()
    {
        using var user = WindowsIdentity.GetCurrent();
        foreach (var name in new[] { OldName, Name })
            if (Read(name) is { } xml)
            {
                if (IsOutdated(xml, name == OldName, user.User!.Value, user.Name, File.Exists)) Create();
                return;
            }
    }

    /// <summary>Never the task of another user, nor one that opens a copy that still exists.</summary>
    public static bool IsOutdated(string xml, bool oldName, string sid, string user, Func<string, bool> exists)
    {
        try
        {
            var all = XDocument.Parse(xml[xml.IndexOf("<Task", StringComparison.Ordinal)..]).Descendants().ToList();
            var owner = all.FirstOrDefault(e => e.Name.LocalName == "Principal")?.Elements().FirstOrDefault(e => e.Name.LocalName == "UserId")?.Value;
            var command = all.FirstOrDefault(e => e.Name.LocalName == "Command")?.Value;
            return (sid.Equals(owner, StringComparison.OrdinalIgnoreCase) || user.Equals(owner, StringComparison.OrdinalIgnoreCase)) && command is not null && (oldName || !exists(command));
        }
        catch (Exception e) when (e is XmlException or ArgumentOutOfRangeException) { return false; }
    }

    private static string? Read(string name)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), ["/Query", "/TN", name, "/XML"]) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        using var process = Process.Start(start);
        if (process is null) return null;
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        var text = process.StandardOutput.ReadToEnd();
        return process.WaitForExit(10_000) && process.ExitCode == 0 ? text : null;
    }

    public static bool Create()
    {
        var file = Path.GetTempFileName();
        try
        {
            using var user = WindowsIdentity.GetCurrent();
            File.WriteAllText(file, Xml(user.User!.Value, Environment.ProcessPath!), System.Text.Encoding.Unicode);
            if (!Run("/Create", "/F", "/TN", Name, "/XML", file)) return false;
            Run("/Delete", "/F", "/TN", OldName); // does not close the program it opened
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        finally { File.Delete(file); }
    }

    /// <summary>XML, because the plain command would stop the program after 72 hours and on battery.</summary>
    public static string Xml(string user, string program) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{user}</UserId></LogonTrigger></Triggers>
          <Principals><Principal id="Author"><UserId>{user}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
            <Priority>5</Priority>
          </Settings>
          <Actions Context="Author"><Exec><Command>{SecurityElement.Escape(program)}</Command></Exec></Actions>
        </Task>
        """;

    private static bool Run(params string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), arguments) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        using var process = Process.Start(start);
        if (process is null) return false;
        process.OutputDataReceived += (_, _) => { };
        process.ErrorDataReceived += (_, _) => { };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process.WaitForExit(10_000) && process.ExitCode == 0;
    }
}
