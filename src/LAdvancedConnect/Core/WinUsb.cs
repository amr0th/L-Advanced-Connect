using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LAdvancedConnect.Core;

public interface IBulkPipe : IDisposable
{
    void Write(byte[] data);
    /// <summary>Null when nothing arrived in time. Zero is a valid empty packet.</summary>
    int? Read(byte[] buffer, TimeSpan timeout);
}

/// <summary>Bulk EP 0x01 OUT / 0x81 IN through the WinUSB driver Windows already uses for these devices.</summary>
public sealed class WinUsbPipe : IBulkPipe
{
    private const byte Out = 0x01, In = 0x81;
    private const uint PipeTransferTimeout = 3;
    private const int ErrorAccessDenied = 5, ErrorSharingViolation = 32, ErrorSemTimeout = 121;
    private readonly SafeFileHandle file;
    private IntPtr usb;

    public WinUsbPipe(string path)
    {
        file = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000080, IntPtr.Zero);
        if (file.IsInvalid) throw Failure("open the device");
        if (!WinUsb_Initialize(file, out usb))
        {
            var error = Failure("open the device");
            file.Dispose();
            throw error;
        }
        SetTimeout(Out, 2000);
    }

    public void Write(byte[] data)
    {
        if (!WinUsb_WritePipe(usb, Out, data, data.Length, out var sent, IntPtr.Zero)) throw Failure("send data");
        if (sent != data.Length) throw new IOException($"Only {sent} of {data.Length} bytes were sent.");
    }

    public int? Read(byte[] buffer, TimeSpan timeout)
    {
        SetTimeout(In, Math.Max(1, (uint)timeout.TotalMilliseconds)); // 0 would wait forever
        if (WinUsb_ReadPipe(usb, In, buffer, buffer.Length, out var read, IntPtr.Zero)) return read;
        if (Marshal.GetLastWin32Error() == ErrorSemTimeout) return null;
        throw Failure("read the answer");
    }

    private void SetTimeout(byte pipe, uint ms) => WinUsb_SetPipePolicy(usb, pipe, PipeTransferTimeout, 4, ref ms);

    private static IOException Failure(string action)
    {
        var code = Marshal.GetLastWin32Error();
        return code is ErrorAccessDenied or ErrorSharingViolation
            ? new IOException("Another program is using the device. Close L-Connect 3 and its services.")
            : new IOException($"Could not {action}: {new Win32Exception(code).Message}");
    }

    public void Dispose()
    {
        if (usb != IntPtr.Zero) { WinUsb_Free(usb); usb = IntPtr.Zero; }
        file.Dispose();
    }

    /// <summary>Paths of the connected devices that expose an interface class. Opens nothing.</summary>
    public static IEnumerable<string> Paths(Guid interfaceClass)
    {
        if (CM_Get_Device_Interface_List_Size(out var length, ref interfaceClass, null, 0) != 0 || length <= 1) return [];
        var buffer = new char[length];
        return CM_Get_Device_Interface_List(ref interfaceClass, null, buffer, length, 0) != 0
            ? []
            : new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_Initialize(SafeFileHandle device, out IntPtr handle);
    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_Free(IntPtr handle);
    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_WritePipe(IntPtr handle, byte pipe, byte[] data, int length, out int sent, IntPtr overlapped);
    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_ReadPipe(IntPtr handle, byte pipe, byte[] data, int length, out int read, IntPtr overlapped);
    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_SetPipePolicy(IntPtr handle, byte pipe, uint policy, uint length, ref uint value);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_Interface_List_SizeW")]
    private static extern int CM_Get_Device_Interface_List_Size(out int length, ref Guid interfaceClass, string? device, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_Interface_ListW")]
    private static extern int CM_Get_Device_Interface_List(ref Guid interfaceClass, string? device, [Out] char[] buffer, int length, uint flags);
}
