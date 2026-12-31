namespace Hydronom.Discovery;

/// <summary>
/// Identity policy reused from PassiveDeviceDiscoveryService and HydRust inventory:
/// OS paths are locators, PWM/analog never yield device identity, and missing identity stays null.
/// </summary>
public static class IdentityRules
{
    public static bool TransportCanCarryIdentity(TransportKind transport) =>
        transport is TransportKind.Usb
            or TransportKind.Uart
            or TransportKind.I2c
            or TransportKind.Spi
            or TransportKind.Can
            or TransportKind.Ethernet
            or TransportKind.HydroLink
            or TransportKind.Virtual;

    public static bool IsPersistentIdentityForbidden(TransportKind transport) =>
        transport is TransportKind.Pwm or TransportKind.Analog;

    public static string? NormalizeIdentity(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        return raw.Trim();
    }

    public static string SessionLocatorKey(TransportKind transport, string endpointLocator) =>
        $"unidentified:{transport}:{endpointLocator}";

    public static string IdentifiedKey(string identity, TransportKind transport, string? mountOrPort) =>
        string.IsNullOrWhiteSpace(mountOrPort)
            ? $"id:{identity}|{transport}"
            : $"id:{identity}|{transport}|{mountOrPort}";

    public static string TypeIdentifiedKey(TransportKind transport, string locator) =>
        $"type:{transport}:{locator}";
}
