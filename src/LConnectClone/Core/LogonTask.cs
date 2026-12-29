using System.Diagnostics;
using System.Security;
using System.Security.Principal;

namespace LConnectClone.Core;

/// <summary>Scheduled task that opens the program, with administrator rights, when the user signs in.</summary>
public static class LogonTask
{
    /// <summary>The uninstaller deletes the task by this name.</summary>
    public const string Name = "L-Connect Advanced";

    public static bool Exists => Run("/Query", "/TN", Name);
    public static bool Delete() => Run("/Delete", "/F", "/TN", Name);

    public static bool Create()
    {
        var file = Path.GetTempFileName();
        try
        {
            using var user = WindowsIdentity.GetCurrent();
            File.WriteAllText(file, Xml(user.User!.Value, Environment.ProcessPath!), System.Text.Encoding.Unicode);
            return Run("/Create", "/F", "/TN", Name, "/XML", file);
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
