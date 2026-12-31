namespace Hydronom.Discovery;

/// <summary>
/// Named HydroLink capability codes. C# <c>Hydronom.Contracts.HydroLinkCapabilityComponentEntryV2</c>
/// stores raw bytes and does not declare these constants. Values were verified against
/// <c>hydrust/crates/hydrust-core/src/capability_page.rs</c> comments on the mirrored HR/2 entry:
/// kind 1=Sensor, 2=ActuatorChannel, 3=BusController, 4=PowerMonitor;
/// bus 1=I2C, 2=SPI, 3=CAN, 4=UART, 5=PWM, 6=Virtual;
/// unit 0=Unknown, 1=m, 2=rad/s, 3=m/s^2, 4=N, 5=Pa, 6=V;
/// flags Bit0=ReadyNow, Bit1=ChannelOnlyUnverifiedLoad, Bit2=AddressCollision.
/// The capability page has no per-unit UID field.
/// </summary>
public static class HydroLinkCapabilityCodes
{
    public const byte KindSensor = 1;
    public const byte KindActuatorChannel = 2;
    public const byte KindBusController = 3;
    public const byte KindPowerMonitor = 4;

    public const byte BusI2c = 1;
    public const byte BusSpi = 2;
    public const byte BusCan = 3;
    public const byte BusUart = 4;
    public const byte BusPwm = 5;
    public const byte BusVirtual = 6;

    public const byte UnitUnknown = 0;
    public const byte UnitMeter = 1;
    public const byte UnitRadPerSec = 2;
    public const byte UnitMeterPerSec2 = 3;
    public const byte UnitNewton = 4;
    public const byte UnitPascal = 5;
    public const byte UnitVolt = 6;

    public const uint FlagReadyNow = 1u << 0;
    public const uint FlagChannelOnlyUnverifiedLoad = 1u << 1;
    public const uint FlagAddressCollision = 1u << 2;

    public static string KindName(byte kind) => kind switch
    {
        KindSensor => "Sensor",
        KindActuatorChannel => "ActuatorChannel",
        KindBusController => "BusController",
        KindPowerMonitor => "PowerMonitor",
        _ => "Unknown"
    };

    public static string? BusName(byte bus) => bus switch
    {
        BusI2c => "I2C",
        BusSpi => "SPI",
        BusCan => "CAN",
        BusUart => "UART",
        BusPwm => "PWM",
        BusVirtual => "Virtual",
        _ => null
    };

    public static string? UnitName(byte unit) => unit switch
    {
        UnitMeter => "m",
        UnitRadPerSec => "rad/s",
        UnitMeterPerSec2 => "m/s^2",
        UnitNewton => "N",
        UnitPascal => "Pa",
        UnitVolt => "V",
        _ => null
    };
}
