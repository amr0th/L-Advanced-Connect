using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;

namespace LAdvancedConnect.Core;

/// <summary>Windows only lets an administrator read the processor and motherboard sensors.</summary>
public static class Administrator
{
    public static bool IsActive { get; } = Check();

    private static bool Check()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>Opens a second copy with administrator rights. False when the user refused.</summary>
    public static bool OpenCopy()
    {
        try { return Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" }) is not null; }
        catch (Win32Exception) { return false; }
    }
}
