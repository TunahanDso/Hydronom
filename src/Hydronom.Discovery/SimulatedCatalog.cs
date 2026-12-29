namespace Hydronom.Discovery;

public static class SimulatedCatalog
{
    public static readonly string[] ExpectedDefaultSensors =
    {
        "Gps", "Imu", "Magnetometer", "Depth", "Pressure"
    };

    public static VirtualTransportBus CreateBus(string scenario, string? recordedHydroLinkPath = null)
    {
        var bus = new VirtualTransportBus();
        foreach (var observation in BuildObservations(scenario, recordedHydroLinkPath))
            bus.Attach(observation);
        return bus;
    }

    public static IReadOnlyList<VirtualEndpointObservation> BuildObservations(string scenario, string? recordedHydroLinkPath)
    {
        var list = DefaultFleet().ToList();
        switch (scenario)
        {
            case "missing-sensor":
                list.RemoveAll(o => o.DeviceType is "Depth" or "Pressure");
                break;
            case "dual-imu":
                list.Add(Imu("i2c:imu-b", "I2C-IMU-B", "0x69", "imu_aux"));
                break;
            case "wrong-identity":
                list.RemoveAll(o => o.MountId == "imu_main");
                list.Add(Imu("i2c:imu-a", "I2C-IMU-A", "0x68", "imu_main") with
                {
                    ClaimedIdentity = "I2C-IMU-CLAIMED",
                    ObservedIdentity = "I2C-IMU-A"
                });
                break;
            case "replaced-device":
                list.RemoveAll(o => o.MountId == "imu_main");
                list.Add(Imu("i2c:imu-a", "I2C-IMU-REPLACED", "0x68", "imu_main"));
                break;
            case "pwm-analog":
                break;
            default:
                break;
        }

        if (!string.IsNullOrWhiteSpace(recordedHydroLinkPath) && File.Exists(recordedHydroLinkPath))
        {
            var doc = RecordedDescriptionLoader.LoadHydroLink(recordedHydroLinkPath);
            var recorded = RecordedDescriptionLoader.ToObservations(doc);
            if (scenario == "missing-sensor")
                recorded = recorded.Where(o => o.DeviceType is not ("Depth" or "Pressure")).ToArray();
            list.AddRange(recorded);
        }

        return list;
    }

    private static IEnumerable<VirtualEndpointObservation> DefaultFleet()
    {
        yield return new VirtualEndpointObservation
        {
            Transport = TransportKind.Usb,
            EndpointLocator = "usb:sim-gps-0",
            ObservedIdentity = "USB-GPS-SN-1001",
            DeviceType = "Gps",
            Vendor = "HydronomSim",
            Product = "USB-GNSS",
            HardwareRevision = "C",
            FirmwareRevision = "1.4.2",
            Capabilities = new[] { "HorizontalPosition", "UtcTime" },
            Units = new[] { "deg", "m" },
            SamplingRateHz = 5,
            SensorQuality = 0.92,
            MountId = "gps_main",
            HardwareSignature = 1001,
            EvidenceSource = "simulated-usb"
        };
        yield return new VirtualEndpointObservation
        {
            Transport = TransportKind.Uart,
            EndpointLocator = "uart:sim-nmea-0",
            ObservedIdentity = null,
            DeviceType = "Gps",
            Vendor = null,
            Product = null,
            Capabilities = new[] { "NmeaSentences" },
            Units = Array.Empty<string>(),
            SamplingRateHz = null,
            SensorQuality = null,
            MountId = "gps_uart",
            EvidenceSource = "simulated-uart",
            Responded = true
        };
        yield return Imu("i2c:imu-a", "I2C-IMU-A", "0x68", "imu_main");
        yield return new VirtualEndpointObservation
        {
            Transport = TransportKind.I2c,
            EndpointLocator = "i2c:mag-0",
            ObservedIdentity = "I2C-MAG-0",
            DeviceType = "Magnetometer",
            Vendor = "HydronomSim",
            Product = "SIM-MAG",
            HardwareRevision = "A",
            FirmwareRevision = "1.0.0",
            Capabilities = new[] { "MagneticField" },
            Units = new[] { "uT" },
            SamplingRateHz = 50,
            SensorQuality = 0.88,
            MountId = "mag_main",
            BusAddress = "0x0C",
            HardwareSignature = 0x0C01,
            EvidenceSource = "simulated-i2c"
        };
        yield return new VirtualEndpointObservation
        {
            Transport = TransportKind.Spi,
            EndpointLocator = "spi:imu-cs0",
            ObservedIdentity = "SPI-IMU-CS0",
            DeviceType = "Imu",
            Vendor = "HydronomSim",
            Product = "SPI-IMU",
            HardwareRevision = "A",
            FirmwareRevision = "3.1.0",
            Capabilities = new[] { "AngularRate", "SpecificForce" },
            Units = new[] { "rad/s", "m/s^2" },
            SamplingRateHz = 200,
            SensorQuality = 0.9,
            MountId = "imu_spi",
            BusAddress = "CS0",
            HardwareSignature = 3100,
            EvidenceSource = "simulated-spi"
        };
        yield return new VirtualEndpointObservation
        {
            Transport = TransportKind.Can,
            EndpointLocator = "can:depth-0",
            ObservedIdentity = "CAN-UID-DEPTH-77",
            DeviceType = "Depth",
            Vendor = "HydronomSim",
            Product = "CAN-DEPTH",
            HardwareRevision = "B",
            FirmwareRevision = "0.9.1",
            Capabilities = new[] { "Depth" },
            Units = new[] { "m" },
            SamplingRateHz = 20,
            SensorQuality = 0.86,
            MountId = "depth_main",
            BusAddress = "node-uid:77",
            HardwareSignature = 77,
            EvidenceSource = "simulated-can"
        };
        yield return new VirtualEndpointObservation
        {
            Transport = TransportKind.Can,
            EndpointLocator = "can:pressure-0",
            ObservedIdentity = "CAN-UID-PRESS-78",
            DeviceType = "Pressure",
            Vendor = "HydronomSim",
            Product = "CAN-BARO",
            HardwareRevision = "B",
            FirmwareRevision = "0.9.1",
            Capabilities = new[] { "Pressure" },
            Units = new[] { "Pa" },
            SamplingRateHz = 20,
            SensorQuality = 0.87,
            MountId = "pressure_main",
            BusAddress = "node-uid:78",
            HardwareSignature = 78,
            EvidenceSource = "simulated-can"
        };
        yield return new VirtualEndpointObservation
        {
            Transport = TransportKind.Ethernet,
            EndpointLocator = "eth:cam-0",
            ObservedIdentity = "MAC:02:00:00:00:00:01",
            DeviceType = "Camera",
            Vendor = "HydronomSim",
            Product = "ETH-CAM",
            HardwareRevision = "A",
            FirmwareRevision = "5.0.0",
            Capabilities = new[] { "ImageFrame" },
            Units = new[] { "px" },
            SamplingRateHz = 15,
            SensorQuality = null,
            MountId = "camera_front",
            HardwareSignature = 1,
            EvidenceSource = "simulated-ethernet"
        };
        yield return new VirtualEndpointObservation
        {
            Transport = TransportKind.Pwm,
            EndpointLocator = "pwm:ch0",
            DeviceType = "DeclaredPwmChannel",
            Capabilities = new[] { "DeclaredChannel" },
            IsActuatorChannel = true,
            ObservedPhysicalEffect = false,
            SamplingRateHz = null,
            SensorQuality = null,
            MountId = "pwm_ch0",
            EvidenceSource = "declared-pwm"
        };
        yield return new VirtualEndpointObservation
        {
            Transport = TransportKind.Analog,
            EndpointLocator = "analog:ain0",
            DeviceType = "DeclaredAnalogChannel",
            Capabilities = new[] { "DeclaredChannel" },
            IsActuatorChannel = false,
            SamplingRateHz = null,
            SensorQuality = null,
            MountId = "analog_ain0",
            EvidenceSource = "declared-analog"
        };
    }

    private static VirtualEndpointObservation Imu(string locator, string identity, string address, string mount) =>
        new()
        {
            Transport = TransportKind.I2c,
            EndpointLocator = locator,
            ObservedIdentity = identity,
            DeviceType = "Imu",
            Vendor = "HydronomSim",
            Product = "SIM-IMU",
            HardwareRevision = "A",
            FirmwareRevision = "1.2.0",
            Capabilities = new[] { "AngularRate", "SpecificForce" },
            Units = new[] { "rad/s", "m/s^2" },
            SamplingRateHz = 100,
            SensorQuality = 0.91,
            MountId = mount,
            BusAddress = address,
            HardwareSignature = 0x68,
            EvidenceSource = "simulated-i2c"
        };
}
