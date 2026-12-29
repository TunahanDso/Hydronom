using Hydronom.Contracts;
using Hydronom.Discovery;
using Xunit;

namespace Hydronom.Discovery.Tests;

public sealed class ProtocolDiscoveryTests
{
    [Fact]
    public void UsbDescriptor_ReadsVidPidSerial_AndBridgeHidesSensor()
    {
        var fabric = SimulatedCatalog.CreateFabric("default");
        var records = new UsbDiscoveryAdapter().Discover(fabric);
        var gps = Assert.Single(records, r => r.DeviceIdentity == "USB-GPS-SN-1001");
        Assert.Equal("Gps", gps.DeviceType);
        Assert.Contains("HorizontalPosition", gps.SupportedCapabilities);
        var bridge = Assert.Single(records, r => r.DeviceIdentity == "FTDI-BRIDGE-9");
        Assert.Equal("UsbSerialBridge", bridge.DeviceType);
        Assert.DoesNotContain("Imu", bridge.SupportedCapabilities);
        var unknown = Assert.Single(records, r => r.EndpointLocator == "usb:unknown-0");
        Assert.Null(unknown.DeviceIdentity);
        Assert.Equal(IdentityStatus.Unidentified, unknown.IdentityStatus);
    }

    [Fact]
    public void Uart_ParsesNmeaAndUbx_AndRejectsBaudMismatch()
    {
        var fabric = SimulatedCatalog.CreateFabric("default");
        var records = new UartDiscoveryAdapter().Discover(fabric);
        var nmea = Assert.Single(records, r => r.EndpointLocator == "uart:nmea-0");
        Assert.Equal("Gps", nmea.DeviceType);
        Assert.Null(nmea.DeviceIdentity);
        var ubx = Assert.Single(records, r => r.EndpointLocator == "uart:ubx-0");
        Assert.Equal("UBX-UID-55", ubx.DeviceIdentity);
        var mismatch = Assert.Single(records, r => r.EndpointLocator == "uart:mismatch-0");
        Assert.Null(mismatch.DeviceIdentity);
        Assert.Contains("baud", mismatch.DiagnosticNote, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void I2c_ScansWhoAmI_AndFlagsAddressConflict()
    {
        var fabric = SimulatedCatalog.CreateFabric("default");
        var records = new I2cDiscoveryAdapter().Discover(fabric);
        Assert.Contains(records, r => r.DeviceType == "Imu" && r.DeviceIdentity == "who:0x68@addr:0x68");
        Assert.Contains(records, r => r.DeviceType == "Magnetometer");

        var conflict = new I2cDiscoveryAdapter().Discover(SimulatedCatalog.CreateFabric("i2c-conflict"));
        Assert.Contains(conflict, r => r.IdentityStatus == IdentityStatus.AddressConflict && r.BusAddress == "0x68");
    }

    [Fact]
    public void Spi_ReadsWhoAmIOnChipSelect()
    {
        var records = new SpiDiscoveryAdapter().Discover(SimulatedCatalog.CreateFabric("default"));
        Assert.Contains(records, r => r.DeviceIdentity == "who:0x71@cs:CS0" && r.DeviceType == "Imu");
        Assert.Contains(records, r => r.EndpointLocator == "spi:CS1" && r.DeviceIdentity is null);
    }

    [Fact]
    public void Can_UsesPersistentUidNotDynamicNodeId()
    {
        var records = new CanDiscoveryAdapter().Discover(SimulatedCatalog.CreateFabric("default"));
        var depth = Assert.Single(records, r => r.DeviceIdentity == "CAN-UID-DEPTH-77");
        Assert.Equal("Depth", depth.DeviceType);
        Assert.DoesNotContain("node-22", depth.DeviceIdentity);
        var unknown = Assert.Single(records, r => r.DeviceIdentity == "CAN-UID-UNKNOWN1");
        Assert.Null(unknown.DeviceType);
    }

    [Fact]
    public void Ethernet_ParsesServiceAnnouncement()
    {
        var records = new EthernetDiscoveryAdapter().Discover(SimulatedCatalog.CreateFabric("default"));
        var cam = Assert.Single(records, r => r.DeviceIdentity == "MAC:02:00:00:00:00:01");
        Assert.Equal("Camera", cam.DeviceType);
        var unknown = Assert.Single(records, r => r.DeviceIdentity == "MAC:02:00:00:00:00:99");
        Assert.Null(unknown.DeviceType);
    }

    [Fact]
    public void HydroLink_ParsesRealCapabilityPageWireFormat()
    {
        var fabric = SimulatedCatalog.CreateFabric("default");
        Assert.True(HydroLinkCapabilityPageV2.TryDecode(fabric.HydroLinkPages[0], out var page));
        Assert.NotNull(page);
        var records = new HydroLinkCapabilityAdapter().Discover(fabric);
        Assert.Contains(records, r => r.DeviceIdentity == "HL-IMU-101" && r.SamplingRateHz == 100);
        var pwm = Assert.Single(records, r => r.EndpointLocator == "hydrolink:component:301");
        Assert.Null(pwm.DeviceIdentity);
        Assert.Equal(IdentityStatus.DeclaredChannelOnly, pwm.IdentityStatus);
        Assert.Equal(EvidenceProvenanceKind.HardwareReported, records.First(r => r.DeviceIdentity == "HL-IMU-101").Provenance);
    }

    [Fact]
    public void PwmAndAnalog_RemainDeclaredChannels()
    {
        var session = new DiscoverySession();
        var state = session.DiscoverSimulated("default", 1);
        Assert.All(state.Inventory.Where(i => i.Transport is TransportKind.Pwm or TransportKind.Analog), r =>
        {
            Assert.Null(r.DeviceIdentity);
            Assert.Equal(IdentityStatus.DeclaredChannelOnly, r.IdentityStatus);
            Assert.Null(r.SamplingRateHz);
        });
    }
}
