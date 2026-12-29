using Hydronom.Contracts;

namespace Hydronom.Discovery;

public static class SimulatedCatalog
{
    public static readonly string[] ExpectedDefaultSensors =
    {
        "Gps", "Imu", "Magnetometer", "Depth", "Pressure"
    };

    public static VirtualHardwareFabric CreateFabric(string scenario)
    {
        var fabric = new VirtualHardwareFabric();
        fabric.Usb.Attach(new VirtualUsbDevice
        {
            Locator = "usb:sim-gps-0",
            VendorId = 0x1209,
            ProductId = 0x0001,
            Serial = "USB-GPS-SN-1001",
            ClaimedSerial = scenario == "wrong-identity" ? "USB-GPS-CLAIMED" : "USB-GPS-SN-1001",
            HardwareRevision = "C",
            FirmwareRevision = "1.4.2"
        });
        fabric.Usb.Attach(new VirtualUsbDevice
        {
            Locator = "usb:ftdi-bridge-0",
            VendorId = 0x0403,
            ProductId = 0x6001,
            Serial = "FTDI-BRIDGE-9",
            HardwareRevision = null,
            FirmwareRevision = null
        });
        fabric.Usb.Attach(new VirtualUsbDevice
        {
            Locator = "usb:unknown-0",
            VendorId = 0xFFFF,
            ProductId = 0x0002,
            Serial = null
        });

        fabric.UartPorts.Add(new VirtualUartPort
        {
            Locator = "uart:nmea-0",
            DeviceBaud = 4800,
            Payload = NmeaCodec.EncodeGga()
        });
        fabric.UartPorts.Add(new VirtualUartPort
        {
            Locator = "uart:ubx-0",
            DeviceBaud = 9600,
            Payload = UbxCodec.EncodeUniqId("UBX-UID-55")
        });
        fabric.UartPorts.Add(new VirtualUartPort
        {
            Locator = "uart:mismatch-0",
            DeviceBaud = 57600,
            Payload = NmeaCodec.EncodeGga()
        });

        byte imuWho = scenario == "replaced-device" ? (byte)0x71 : (byte)0x68;
        fabric.I2c.Attach(new I2cRegisterDevice(0x68, new Dictionary<byte, byte>
        {
            [0x75] = imuWho
        }));
        fabric.I2c.Attach(new I2cRegisterDevice(0x0C, new Dictionary<byte, byte> { [0x0F] = 0x3D }));

        if (scenario == "dual-imu")
        {
            fabric.I2c.Attach(new I2cRegisterDevice(0x69, new Dictionary<byte, byte> { [0x75] = 0x68 }));
        }

        if (scenario == "i2c-conflict")
        {
            fabric.I2c.Attach(new I2cRegisterDevice(0x68, new Dictionary<byte, byte> { [0x75] = 0x71 }));
        }

        if (scenario == "wrong-identity")
        {
            // WHO_AM_I reports IMU, but a second read path is not used; mismatch is injected by catalog vs claimed later.
        }

        fabric.Spi.Attach(new SpiWhoAmIDevice("CS0", 0x71));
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
            Name = "vendor.unknown",
            HardwareRevision = null,
            FirmwareRevision = null
        });

        fabric.Ethernet.Attach(new VirtualEthernetAnnouncement
        {
            Mac = "02:00:00:00:00:01",
            Service = "_hyd-cam._tcp",
            ProductHint = "ETH-CAM"
        });
        fabric.Ethernet.Attach(new VirtualEthernetAnnouncement
        {
            Mac = "02:00:00:00:00:99",
            Service = "_unknown._tcp",
            ProductHint = null
        });

        AddHydroLinkPages(fabric, scenario);

        fabric.DeclaredChannels.Add(new DeclaredChannel(TransportKind.Pwm, "pwm:ch0", "pwm_ch0"));
        fabric.DeclaredChannels.Add(new DeclaredChannel(TransportKind.Analog, "analog:ain0", "analog_ain0"));
        return fabric;
    }

    private static void AddHydroLinkPages(VirtualHardwareFabric fabric, string scenario)
    {
        var imu = new HydroLinkCapabilityComponentEntryV2(
            101, 1, 1, EvidenceProvenanceKind.HardwareReported, ComponentHealthCodeV1.Healthy,
            3, 0x07, 1000, 0x03, 0x01, 0);
        var depth = new HydroLinkCapabilityComponentEntryV2(
            201, 1, 3, EvidenceProvenanceKind.HardwareReported, ComponentHealthCodeV1.Healthy,
            1, 0x01, 200, 0x03, 0x01, 0);
        var pwm = new HydroLinkCapabilityComponentEntryV2(
            301, 2, 5, EvidenceProvenanceKind.UserDeclared, ComponentHealthCodeV1.Unknown,
            4, 0x00, 0, 0x01, 0x02, 0);

        var entries = new List<HydroLinkCapabilityComponentEntryV2> { imu, pwm };
        if (scenario != "missing-sensor")
            entries.Insert(1, depth);

        byte total = (byte)Math.Ceiling(entries.Count / 4.0);
        for (byte page = 0; page < total; page++)
        {
            var slice = entries.Skip(page * 4).Take(4).ToArray();
            var pageObj = new HydroLinkCapabilityPageV2(1, page, total, 0x000FUL, 0x0005UL, slice);
            fabric.HydroLinkPages.Add(HydroLinkWire.EncodePage(pageObj));
        }

        fabric.HydroLinkHardwareUids[101] = "HL-IMU-101";
        if (scenario != "missing-sensor")
            fabric.HydroLinkHardwareUids[201] = "HL-DEPTH-201";
    }
}
