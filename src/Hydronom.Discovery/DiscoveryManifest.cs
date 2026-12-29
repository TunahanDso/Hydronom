namespace Hydronom.Discovery;

/// <summary>
/// Expected identities owned by the discovery side, not by emulator side fields.
/// </summary>
public sealed class DiscoveryManifest
{
    public Dictionary<string, string> ExpectedUsbSerialByPort { get; } = new(StringComparer.Ordinal);

    public static DiscoveryManifest Default(string scenario)
    {
        var manifest = new DiscoveryManifest();
        manifest.ExpectedUsbSerialByPort["usb:sim-gps-0"] =
            scenario == "wrong-identity" ? "USB-GPS-CLAIMED" : "USB-GPS-SN-1001";
        manifest.ExpectedUsbSerialByPort["usb:ftdi-bridge-0"] = "FTDI-BRIDGE-9";
        return manifest;
    }
}
