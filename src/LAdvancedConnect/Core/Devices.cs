namespace LAdvancedConnect.Core;

public enum DeviceKind { UniversalScreen, UniversalScreenLight, HydroShift2, WirelessSender, WirelessReceiver }

public sealed record Device(DeviceKind Kind, string Name, string UsbId, string Path);

public static class Devices
{
    private static readonly Guid[] Interfaces =
        [new("88BAE032-5A81-49f0-BC3D-A4FF138216D6"), new("1D4B2365-4749-48EA-B38A-7C6FDDDD7E26")];

    private static readonly (string Id, DeviceKind Kind, string Name)[] Known =
    [
        ("1CBE:A088", DeviceKind.UniversalScreen, "Universal Screen 8.8\""),
        ("0416:8050", DeviceKind.UniversalScreenLight, "Universal Screen 8.8\" (lighting)"),
        ("1CBE:A021", DeviceKind.HydroShift2, "HydroShift II LCD-C"),
        ("0416:8040", DeviceKind.WirelessSender, "L-Wireless (sender)"),
        ("0416:8041", DeviceKind.WirelessReceiver, "L-Wireless (receiver)"),
    ];

    public static IReadOnlyList<Device> Scan() =>
        [.. Interfaces.SelectMany(WinUsbPipe.Paths).Select(Describe).OfType<Device>().OrderBy(d => d.Kind)];

    public static Device? Describe(string path)
    {
        foreach (var (id, kind, name) in Known)
            if (path.Contains($"vid_{id[..4]}&pid_{id[5..]}", StringComparison.OrdinalIgnoreCase))
                return new Device(kind, name, id, path);
        return null;
    }
}
