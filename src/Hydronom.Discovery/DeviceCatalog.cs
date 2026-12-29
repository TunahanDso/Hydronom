using Hydronom.Contracts;

namespace Hydronom.Discovery;

public sealed record CatalogDeviceProfile(
    string DeviceType,
    string Vendor,
    string Product,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<string> Units,
    double? NominalRateHz);

/// <summary>
/// Maps protocol signatures to device profiles. Unknown signatures stay unidentified.
/// </summary>
public static class DeviceCatalog
{
    public static CatalogDeviceProfile? FromUsb(ushort vid, ushort pid) => (vid, pid) switch
    {
        (0x1209, 0x0001) => new("Gps", "HydronomSim", "USB-GNSS", new[] { "HorizontalPosition", "UtcTime" }, new[] { "deg", "m" }, 5),
        (0x0403, 0x6001) => new("UsbSerialBridge", "FTDI", "FT232", new[] { "SerialBridge" }, Array.Empty<string>(), null),
        (0x10C4, 0xEA60) => new("UsbSerialBridge", "SiliconLabs", "CP210x", new[] { "SerialBridge" }, Array.Empty<string>(), null),
        _ => null
    };

    public static CatalogDeviceProfile? FromWhoAmI(byte whoAmI) => whoAmI switch
    {
        0x68 => new("Imu", "HydronomSim", "SIM-IMU-MPU", new[] { "AngularRate", "SpecificForce" }, new[] { "rad/s", "m/s^2" }, 100),
        0x71 => new("Imu", "HydronomSim", "SIM-IMU-SPI", new[] { "AngularRate", "SpecificForce" }, new[] { "rad/s", "m/s^2" }, 200),
        0x3D => new("Magnetometer", "HydronomSim", "SIM-MAG", new[] { "MagneticField" }, new[] { "uT" }, 50),
        _ => null
    };

    public static CatalogDeviceProfile? FromCanName(string name) => name switch
    {
        "hydronom.depth" => new("Depth", "HydronomSim", "CAN-DEPTH", new[] { "Depth" }, new[] { "m" }, 20),
        "hydronom.pressure" => new("Pressure", "HydronomSim", "CAN-BARO", new[] { "Pressure" }, new[] { "Pa" }, 20),
        _ => null
    };

    public static CatalogDeviceProfile? FromEthernetService(string service) => service switch
    {
        "_hyd-cam._tcp" => new("Camera", "HydronomSim", "ETH-CAM", new[] { "ImageFrame" }, new[] { "px" }, 15),
        _ => null
    };

    public static CatalogDeviceProfile? FromUartProtocol(string protocol) => protocol switch
    {
        "NMEA0183" => new("Gps", "Unknown", "NMEA-TALKER", new[] { "NmeaSentences" }, Array.Empty<string>(), null),
        "UBX" => new("Gps", "u-blox", "UBX-GNSS", new[] { "HorizontalPosition", "UtcTime" }, new[] { "deg", "m" }, 5),
        _ => null
    };

    public static string? UnitFromHydroLink(byte unitCode) => unitCode switch
    {
        1 => "m",
        2 => "rad/s",
        3 => "m/s^2",
        4 => "N",
        5 => "Pa",
        6 => "V",
        _ => null
    };

    public static string HydroLinkKindName(byte kindCode) => kindCode switch
    {
        1 => "Sensor",
        2 => "ActuatorChannel",
        3 => "BusController",
        4 => "PowerMonitor",
        _ => "Unknown"
    };

    public static string? HydroLinkBusName(byte busCode) => busCode switch
    {
        1 => "I2C",
        2 => "SPI",
        3 => "CAN",
        4 => "UART",
        5 => "PWM",
        6 => "Virtual",
        _ => null
    };

    public static EvidenceProvenanceKind ProvenanceFrom(EvidenceProvenanceKind value) => value;
}
