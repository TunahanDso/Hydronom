using Hydronom.Contracts;
using Hydronom.Discovery;
using Xunit;

namespace Hydronom.Discovery.Tests;

public sealed class ProtocolDiscoveryTests
{
    private static DiscoveryManifest Manifest => DiscoveryManifest.Default("default");

    [Fact]
    public void UsbDescriptor_ReadsVidPidSerial_AndBridgeHidesSensor()
    {
        var records = new UsbDiscoveryAdapter().Discover(SimulatedCatalog.CreateFabric("default"), Manifest);
        var gps = Assert.Single(records, r => r.DeviceIdentity == "USB-GPS-SN-1001");
        Assert.Equal("Gps", gps.DeviceType);
        Assert.Equal("C", gps.HardwareRevision);
        Assert.Equal("1.4.2", gps.FirmwareRevision);
        Assert.Equal("usb:sim-gps-0", gps.BusAddress);
        Assert.Null(gps.SamplingRateHz);
        Assert.Equal(5, gps.CatalogNominalRateHz);
        var bridge = Assert.Single(records, r => r.DeviceIdentity == "FTDI-BRIDGE-9");
        Assert.Equal("UsbSerialBridge", bridge.DeviceType);
        var unknown = Assert.Single(records, r => r.EndpointLocator == "usb:unknown-0");
        Assert.Null(unknown.DeviceIdentity);
        Assert.Equal(InventoryEvidenceState.RespondingUnidentified, unknown.EvidenceState);
        var malformed = Assert.Single(records, r => r.EndpointLocator == "usb:malformed-0");
        Assert.Contains("malformed", malformed.DiagnosticNote, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Uart_ParsesNmeaAndUbx_AndRejectsBaudMismatch()
    {
        var records = new UartDiscoveryAdapter().Discover(SimulatedCatalog.CreateFabric("default"), Manifest);
        var nmea = Assert.Single(records, r => r.EndpointLocator == "uart:nmea-0");
        Assert.Equal("Gps", nmea.DeviceType);
        Assert.Null(nmea.DeviceIdentity);
        Assert.Equal(IdentityStatus.TypeIdentified, nmea.IdentityStatus);
        var ubx = Assert.Single(records, r => r.EndpointLocator == "uart:ubx-0");
        Assert.Equal("UBX-UID-55", ubx.DeviceIdentity);
        var mismatch = Assert.Single(records, r => r.EndpointLocator == "uart:mismatch-0");
        Assert.Null(mismatch.DeviceIdentity);
    }

    [Fact]
    public void I2c_UsesPerUnitUid_NotWhoAmIPlusAddress()
    {
        var records = new I2cDiscoveryAdapter().Discover(SimulatedCatalog.CreateFabric("default"), Manifest);
        Assert.Contains(records, r => r.DeviceIdentity == "I2C-UNIT-A" && r.DeviceType == "Imu");
        var typeOnly = Assert.Single(records, r => r.BusAddress == "0x1E");
        Assert.Null(typeOnly.DeviceIdentity);
        Assert.Equal(IdentityStatus.TypeIdentified, typeOnly.IdentityStatus);
        Assert.Equal("Magnetometer", typeOnly.DeviceType);

        var conflict = new I2cDiscoveryAdapter().Discover(SimulatedCatalog.CreateFabric("i2c-conflict"), Manifest);
        Assert.Contains(conflict, r => r.IdentityStatus == IdentityStatus.AddressConflict && r.BusAddress == "0x68");
    }

    [Fact]
    public void Spi_ReadsWhoAmIAndUidOnChipSelect()
    {
        var records = new SpiDiscoveryAdapter().Discover(SimulatedCatalog.CreateFabric("default"), Manifest);
        Assert.Contains(records, r => r.DeviceIdentity == "SPI-UNIT-CS0" && r.DeviceType == "Imu");
        Assert.Contains(records, r => r.EndpointLocator == "spi:CS1" && r.DeviceIdentity is null);
    }

    [Fact]
    public void Can_UsesPersistentUidAndRejectsMalformedFrames()
    {
        var records = new CanDiscoveryAdapter().Discover(SimulatedCatalog.CreateFabric("default"), Manifest);
        var depth = Assert.Single(records, r => r.DeviceIdentity == "CAN-UID-DEPTH-77");
        Assert.Equal("Depth", depth.DeviceType);
        Assert.Equal("B", depth.HardwareRevision);
        Assert.DoesNotContain("node-22", depth.InventoryKey);
        Assert.Contains(records, r => r.DiagnosticNote.Contains("malformed", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Ethernet_ParsesAnnouncementAndRejectsMalformed()
    {
        var records = new EthernetDiscoveryAdapter().Discover(SimulatedCatalog.CreateFabric("default"), Manifest);
        Assert.Contains(records, r => r.DeviceIdentity == "MAC:02:00:00:00:00:01" && r.DeviceType == "Camera");
        Assert.Contains(records, r => r.EndpointLocator == "eth:malformed");
    }

    [Fact]
    public void HydroLink_UsesContractCodesAndLeavesIdentityNull()
    {
        var fabric = SimulatedCatalog.CreateFabric("default");
        Assert.True(File.Exists(RecordedDescriptionLoader.DefaultFixturePath()) || fabric.HydroLinkPages.Count > 0);
        Assert.True(HydroLinkCapabilityPageV2.TryDecode(fabric.HydroLinkPages[0], out var page));
        Assert.NotNull(page);
        var records = new HydroLinkCapabilityAdapter().Discover(fabric, Manifest);
        var sensor = Assert.Single(records, r => r.EndpointLocator == "hydrolink:component:101");
        Assert.Null(sensor.DeviceIdentity);
        Assert.Equal("Sensor", sensor.DeviceType);
        Assert.Null(sensor.Vendor);
        Assert.Equal(100, sensor.SamplingRateHz);
        Assert.Equal(SamplingRateSource.ProtocolReported, sensor.SamplingRateSource);
        Assert.Equal(DataOrigin.RecordedDescription, sensor.Origin);
        var pwm = Assert.Single(records, r => r.EndpointLocator == "hydrolink:component:301");
        Assert.Equal(IdentityStatus.DeclaredChannelOnly, pwm.IdentityStatus);
    }

    [Fact]
    public void HydroLinkCodes_MatchHydRustCapabilityPageComments()
    {
        Assert.Equal(1, HydroLinkCapabilityCodes.KindSensor);
        Assert.Equal(2, HydroLinkCapabilityCodes.KindActuatorChannel);
        Assert.Equal(5, HydroLinkCapabilityCodes.BusPwm);
        Assert.Equal(3, HydroLinkCapabilityCodes.UnitMeterPerSec2);
        Assert.Equal(1u << 1, HydroLinkCapabilityCodes.FlagChannelOnlyUnverifiedLoad);
    }
}
