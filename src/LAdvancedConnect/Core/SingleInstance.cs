using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace LAdvancedConnect.Core;

/// <summary>Only one copy can use the devices. A second one shows the window of the first, which may be hidden in the tray.</summary>
public static class SingleInstance
{
    /// <summary>The uninstaller looks for this mutex. The names are those of the older versions, so that one of them never runs together with this one.</summary>
    private const string MutexName = @"Local\LConnectClone.Running", ShowName = @"Local\LConnectClone.Show";
    private static Mutex? mutex;
    private static EventWaitHandle? show;
    private static RegisteredWaitHandle? waiting;

    /// <summary>True when another copy is open and was asked to show its window.</summary>
    public static bool ShowOther()
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(ShowName, out var other)) return false;
            using (other)
            {
                AllowSetForegroundWindow(-1);
                return other.Set();
            }
        }
        catch (UnauthorizedAccessException) { return false; }
    }

    /// <summary>Waits for a copy that is still closing, because it holds the devices. <paramref name="asked"/> runs on a worker thread.</summary>
    public static void Hold(Action asked)
    {
        // The other copy may have other rights (administrator or not), so the access is given to whoever is signed in here.
        var user = new SecurityIdentifier(WellKnownSidType.InteractiveSid, null);
        if (mutex is null)
        {
            var access = new MutexSecurity();
            access.AddAccessRule(new(user, MutexRights.Synchronize | MutexRights.Modify, AccessControlType.Allow));
            access.AddAccessRule(new(WindowsIdentity.GetCurrent().User!, MutexRights.FullControl, AccessControlType.Allow));
            mutex = MutexAcl.Create(false, MutexName, out _, access);
            try { if (!mutex.WaitOne(TimeSpan.FromSeconds(20))) Log.Write("The previous copy is still closing."); }
            catch (AbandonedMutexException) { } // it ended without cleaning up; the mutex is ours
        }
        var rights = new EventWaitHandleSecurity();
        rights.AddAccessRule(new(user, EventWaitHandleRights.Synchronize | EventWaitHandleRights.Modify, AccessControlType.Allow));
        rights.AddAccessRule(new(WindowsIdentity.GetCurrent().User!, EventWaitHandleRights.FullControl, AccessControlType.Allow));
        show = EventWaitHandleAcl.Create(false, EventResetMode.AutoReset, ShowName, out _, rights);
        waiting = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => asked(), null, Timeout.Infinite, false);
    }

    /// <summary>From here on a new copy no longer calls this one: it waits for this one to end.</summary>
    public static void StopListening()
    {
        waiting?.Unregister(null);
        show?.Dispose();
        (waiting, show) = (null, null);
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int process);
}
