using Hydronom.Contracts;

namespace Hydronom.Discovery;

public static class SimulatedCatalog
{
    public static readonly string[] ExpectedDefaultSensors =
    {
        "Gps", "Imu", "Magnetometer", "Depth", "Pressure"
    };

    public static VirtualHardwareFabric CreateFabric(string scenario, string? recordedFixturePath = null)
    {
        var fabric = new VirtualHardwareFabric();
        fabric.Usb.Attach(new VirtualUsbDevice
        {
            Port = "usb:sim-gps-0",
            VendorId = 0x1209,
            ProductId = 0x0001,
            Serial = "USB-GPS-SN-1001",
            HardwareRevision = "C",
            FirmwareRevision = "1.4.2"
        });
        fabric.Usb.Attach(new VirtualUsbDevice
        {
            Port = "usb:ftdi-bridge-0",
            VendorId = 0x0403,
            ProductId = 0x6001,
            Serial = "FTDI-BRIDGE-9"
        });
        fabric.Usb.Attach(new VirtualUsbDevice
        {
            Port = "usb:unknown-0",
            VendorId = 0xFFFF,
            ProductId = 0x0002,
            Serial = null
        });
        fabric.Usb.Attach(new VirtualUsbDevice
        {
            Port = "usb:malformed-0",
            VendorId = 0,
            ProductId = 0,
            ForcedDescriptor = new byte[] { 4, 1, 0, 0 }
        });

        fabric.UartPorts.Add(new VirtualUartPort { Locator = "uart:nmea-0", DeviceBaud = 4800, Payload = NmeaCodec.EncodeGga() });
        fabric.UartPorts.Add(new VirtualUartPort { Locator = "uart:ubx-0", DeviceBaud = 9600, Payload = UbxCodec.EncodeUniqId("UBX-UID-55") });
        fabric.UartPorts.Add(new VirtualUartPort { Locator = "uart:mismatch-0", DeviceBaud = 57600, Payload = NmeaCodec.EncodeGga() });

        string imuUid = scenario == "replaced-device" ? "I2C-UNIT-REPLACED" : "I2C-UNIT-A";
        fabric.I2c.Attach(new I2cRegisterDevice(0x68, new Dictionary<byte, byte> { [0x75] = 0x68 }, imuUid));
        fabric.I2c.Attach(new I2cRegisterDevice(0x0C, new Dictionary<byte, byte> { [0x0F] = 0x3D }, "I2C-MAG-UNIT"));
        fabric.I2c.Attach(new I2cRegisterDevice(0x1E, new Dictionary<byte, byte> { [0x0F] = 0x3D }));

        if (scenario == "dual-imu")
            fabric.I2c.Attach(new I2cRegisterDevice(0x69, new Dictionary<byte, byte> { [0x75] = 0x68 }, "I2C-UNIT-B"));

        if (scenario == "i2c-conflict")
            fabric.I2c.Attach(new I2cRegisterDevice(0x68, new Dictionary<byte, byte> { [0x75] = 0x71 }, "I2C-UNIT-CONFLICT"));

        fabric.Spi.Attach(new SpiWhoAmIDevice("CS0", 0x71, "SPI-UNIT-CS0"));
        fabric.Spi.Attach(new SpiWhoAmIDevice("CS1", 0x00));

        if (scenario != "missing-sensor")
        {
            fabric.Can.Attach(new VirtualCanNode
            {
                DynamicNodeId = 22,
                PersistentUid = "CAN-UID-DEPTH-77",
                Name = "hydronom.depth",
                HardwareRevision = "B",
                FirmwareRevision = "0.9.1"
            });
            fabric.Can.Attach(new VirtualCanNode
            {
                DynamicNodeId = 23,
                PersistentUid = "CAN-UID-PRESS-78",
                Name = "hydronom.pressure",
                HardwareRevision = "B",
                FirmwareRevision = "0.9.1"
            });
        }

        fabric.Can.Attach(new VirtualCanNode
        {
            DynamicNodeId = 24,
            PersistentUid = "CAN-UID-UNKNOWN1",
            Name = "vendor.unknown"
        });
        fabric.Can.Attach(new VirtualCanNode
        {
            DynamicNodeId = 25,
            PersistentUid = "CAN-UID-BADFRAME",
            Name = "bad",
            ForcedFrame = new byte[] { 25, 1, 2 }
        });
        fabric.MalformedCanFrames.Add(new byte[] { 1, 2, 3 });

        fabric.Ethernet.Attach(new VirtualEthernetAnnouncement
        {
            Mac = "02:00:00:00:00:01",
            Service = "_hyd-cam._tcp",
            ProductHint = "ETH-CAM"
        });
        fabric.Ethernet.Attach(new VirtualEthernetAnnouncement
        {
            Mac = "02:00:00:00:00:99",
            Service = "_unknown._tcp"
        });
        fabric.MalformedEthernetFrames.Add(System.Text.Encoding.UTF8.GetBytes("NOT-AN-ANNOUNCEMENT"));

        recordedFixturePath ??= RecordedDescriptionLoader.DefaultFixturePath();
        if (File.Exists(recordedFixturePath))
        {
            foreach (var page in RecordedDescriptionLoader.LoadHydroLinkPages(recordedFixturePath))
                fabric.HydroLinkPages.Add(page);
        }
        else
        {
            AddHydroLinkPages(fabric, scenario);
        }

        if (scenario == "missing-sensor")
        {
            // Recorded fixture still contains depth; drop depth pages' depth entries by rebuilding live pages.
            fabric.HydroLinkPages.Clear();
            AddHydroLinkPages(fabric, scenario);
        }

        fabric.DeclaredChannels.Add(new DeclaredChannel(TransportKind.Pwm, "pwm:ch0", "pwm_ch0"));
        fabric.DeclaredChannels.Add(new DeclaredChannel(TransportKind.Analog, "analog:ain0", "analog_ain0"));
        return fabric;
    }

    public static void AddHydroLinkPages(VirtualHardwareFabric fabric, string scenario)
    {
        var imu = new HydroLinkCapabilityComponentEntryV2(
            101, HydroLinkCapabilityCodes.KindSensor, HydroLinkCapabilityCodes.BusI2c,
            EvidenceProvenanceKind.HardwareReported, ComponentHealthCodeV1.Healthy,
            HydroLinkCapabilityCodes.UnitMeterPerSec2, 0x07, 1000, 0x03, HydroLinkCapabilityCodes.FlagReadyNow, 0);
        var depth = new HydroLinkCapabilityComponentEntryV2(
            201, HydroLinkCapabilityCodes.KindSensor, HydroLinkCapabilityCodes.BusCan,
            EvidenceProvenanceKind.HardwareReported, ComponentHealthCodeV1.Healthy,
            HydroLinkCapabilityCodes.UnitMeter, 0x01, 200, 0x03, HydroLinkCapabilityCodes.FlagReadyNow, 0);
        var pwm = new HydroLinkCapabilityComponentEntryV2(
            301, HydroLinkCapabilityCodes.KindActuatorChannel, HydroLinkCapabilityCodes.BusPwm,
            EvidenceProvenanceKind.UserDeclared, ComponentHealthCodeV1.Unknown,
            HydroLinkCapabilityCodes.UnitNewton, 0x00, 0, 0x01, HydroLinkCapabilityCodes.FlagChannelOnlyUnverifiedLoad, 0);

        var entries = new List<HydroLinkCapabilityComponentEntryV2> { imu, pwm };
        if (scenario != "missing-sensor")
            entries.Insert(1, depth);

        byte total = (byte)Math.Ceiling(entries.Count / 4.0);
        for (byte page = 0; page < total; page++)
        {
            var slice = entries.Skip(page * 4).Take(4).ToArray();
            fabric.HydroLinkPages.Add(HydroLinkWire.EncodePage(new HydroLinkCapabilityPageV2(1, page, total, 0x000FUL, 0x0005UL, slice)));
        }
    }
}
