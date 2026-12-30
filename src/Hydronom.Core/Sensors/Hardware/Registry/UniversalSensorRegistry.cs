using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace Hydronom.Core.Sensors.Hardware.Registry;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SensorFamilyDomain
{
    Navigation = 0,
    EnvironmentalPerception = 1,
    MarineAndUnderwater = 2,
    PowerAndSystemHealth = 3
}

/// <summary>
/// P10.2 Section 4: Explicit 7-dimensional support status per sensor family.
/// Listing a sensor in the registry NEVER implies it is driver-implemented or hardware-verified.
/// </summary>
public sealed record SensorSupportMatrix(
    bool ContractDefined,
    bool SimulationSupported,
    bool DriverImplemented,
    bool ReplayVerified,
    bool VirtualTransportVerified,
    bool PhysicalBenchVerified,
    bool FieldVerified);

public sealed record UniversalSensorEntry(
    string SensorTypeId,
    string DisplayName,
    SensorFamilyDomain Domain,
    IReadOnlyList<string> SupportedProtocols,
    IReadOnlyList<string> BusTypes,
    string OwnershipLayer,
    SensorSupportMatrix Support,
    string EvidenceSummary);

public sealed record DriverSelectionCandidate(
    string DriverId,
    string DriverClass,
    string ProtocolId,
    double CompatibilityScore01,
    string Reason);

/// <summary>
/// P10.2 Section 4: Extensible, honest Universal Sensor Registry covering all 27 sensor families
/// across Navigation, Environmental Perception, Marine/Underwater, and Power/System Health.
/// </summary>
public sealed class UniversalSensorRegistry
{
    private readonly Dictionary<string, UniversalSensorEntry> _entries = new(StringComparer.OrdinalIgnoreCase);

    public UniversalSensorRegistry()
    {
        RegisterDefaults();
    }

    public IReadOnlyList<UniversalSensorEntry> GetAll() =>
        _entries.Values.OrderBy(e => e.Domain).ThenBy(e => e.SensorTypeId, StringComparer.OrdinalIgnoreCase).ToArray();

    public UniversalSensorEntry? GetById(string sensorTypeId) =>
        string.IsNullOrWhiteSpace(sensorTypeId) ? null : _entries.GetValueOrDefault(sensorTypeId.Trim());

    public void RegisterOrUpdate(UniversalSensorEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(entry.SensorTypeId))
            throw new ArgumentException("SensorTypeId is required.");
        _entries[entry.SensorTypeId.Trim()] = entry;
    }

    public IReadOnlyList<UniversalSensorEntry> QueryByDomain(SensorFamilyDomain domain) =>
        _entries.Values.Where(e => e.Domain == domain).ToArray();

    public DriverSelectionCandidate? SelectBestDriverForProtocol(string protocolId)
    {
        if (string.IsNullOrWhiteSpace(protocolId))
            return null;

        string p = protocolId.Trim().ToUpperInvariant();
        return p switch
        {
            "NMEA-0183" or "NMEA0183" => new DriverSelectionCandidate(
                "Hydronom.Nmea0183Gnss", "NmeaGnssSensorBackend", "NMEA-0183", 0.98,
                "Production NMEA 0183 GGA/RMC/GSA/GSV + WGS-84 ENU driver."),
            "UBX" or "UBLOX-UBX" => new DriverSelectionCandidate(
                "Hydronom.UbloxUbxGnss", "UbxGnssSensorBackend", "UBX", 0.99,
                "Production u-blox UBX NAV-PVT / MON-VER binary GNSS/RTK driver."),
            "WITMOTION-WT901" or "WITMOTION" => new DriverSelectionCandidate(
                "Hydronom.WitMotionWT901", "WitMotionImuSensorBackend", "WitMotion-WT901", 0.97,
                "Production WitMotion WT901/JY901 11-byte 9-DOF+Temp binary IMU driver."),
            "BNO085-RVC" or "BNO085" => new DriverSelectionCandidate(
                "Hydronom.Bno085UartRvc", "Bno085RvcImuSensorBackend", "BNO085-RVC", 0.97,
                "Production Bosch/CEVA BNO085 19-byte UART-RVC IMU/AHRS driver."),
            "MS5837-I2C" or "MS5837" => new DriverSelectionCandidate(
                "Hydronom.Ms5837Depth", "Ms5837DepthSensorBackend", "MS5837-I2C", 0.96,
                "Production TE Connectivity MS5837-30BA/02BA 2nd-order compensated depth/pressure driver over II2cRegisterBus."),
            "BMP280-I2C" or "BMP280" or "BME280" => new DriverSelectionCandidate(
                "Hydronom.Bmp280Barometer", "Bmp280ProtocolCodec", "BMP280-I2C", 0.95,
                "Bosch BMP280 datasheet compensated barometric pressure/altitude codec over II2cRegisterBus."),
            "INA226-I2C" or "INA226" or "INA219" => new DriverSelectionCandidate(
                "Hydronom.Ina226Power", "Ina226PowerMonitor", "INA226-I2C", 0.96,
                "TI INA226 datasheet voltage/current/power monitor over II2cRegisterBus."),
            "TFMINI-S" or "TFMINI" => new DriverSelectionCandidate(
                "Hydronom.TfminiSRange", "TfminiSRangeSensorBackend", "TFmini-S", 0.96,
                "Benewake TFmini-S 9-byte UART LiDAR rangefinder driver."),
            _ => null
        };
    }

    private void RegisterDefaults()
    {
        // --- 1. NAVIGATION (8) ---
        Add("gnss", "GNSS Receiver", SensorFamilyDomain.Navigation,
            new[] { "NMEA-0183", "UBX" }, new[] { "UART", "USB-Serial" }, "Hydronom.Core + Hydronom.Runtime",
            new(true, true, true, true, true, false, false),
            "NmeaGnssSensorBackend + UbxGnssSensorBackend verified via L2/L3; L4 physical bench NOT_VERIFIED.");

        Add("rtk_gnss", "RTK GNSS Receiver", SensorFamilyDomain.Navigation,
            new[] { "UBX", "NMEA-0183" }, new[] { "UART", "USB-Serial", "Ethernet" }, "Hydronom.Core + Hydronom.Runtime",
            new(true, true, true, true, true, false, false),
            "UBX NAV-PVT carrSoln (RTK Float/Fixed) & NMEA GGA FixQuality 4/5 verified via L2/L3; RTCM3 base correction stream not yet implemented.");

        Add("imu", "Inertial Measurement Unit (IMU)", SensorFamilyDomain.Navigation,
            new[] { "WitMotion-WT901", "BNO085-RVC" }, new[] { "UART", "USB-Serial", "I2C", "SPI" }, "Hydronom.Core + HydRust",
            new(true, true, true, true, true, false, false),
            "WitMotion WT901 & BNO085 UART-RVC verified L2/L3; BNO055/MPU6050/ICM-20948 evaluated for HydRust embedded I2C/SPI HAL.");

        Add("ahrs", "Attitude & Heading Reference System (AHRS)", SensorFamilyDomain.Navigation,
            new[] { "WitMotion-WT901", "BNO085-RVC" }, new[] { "UART", "USB-Serial" }, "Hydronom.Core",
            new(true, true, true, true, true, false, false),
            "Fused Euler roll/pitch/yaw & heading outputs decoded from WT901 (0x53) and BNO085 UART-RVC.");

        Add("magnetometer", "3-Axis Magnetometer", SensorFamilyDomain.Navigation,
            new[] { "WitMotion-WT901" }, new[] { "UART", "I2C", "SPI" }, "Hydronom.Core + HydRust",
            new(true, true, true, true, true, false, false),
            "WitMotion 0x54 mag decode + 3D hard/soft-iron calibration verified L2/L3; L4 physical compass swing NOT_VERIFIED.");

        Add("barometer", "Barometric Pressure Sensor", SensorFamilyDomain.Navigation,
            new[] { "BMP280-I2C" }, new[] { "I2C", "SPI" }, "Hydronom.Core (HAL) + HydRust",
            new(true, false, true, false, true, false, false),
            "Bosch BMP280 compensation codec & surface pressure zero calibration verified on virtual register bus; L4 I2C hardware NOT_VERIFIED.");

        Add("altimeter", "Barometric / Range Altimeter", SensorFamilyDomain.Navigation,
            new[] { "BMP280-I2C", "TFmini-S" }, new[] { "I2C", "UART" }, "Hydronom.Core + Hydronom.Simulation",
            new(true, true, true, false, true, false, false),
            "Barometric altitude (BMP280) and laser AGL (TFmini-S) verified on virtual transports; L4 hardware NOT_VERIFIED.");

        Add("wheel_encoder", "Wheel Quadrature Encoder", SensorFamilyDomain.Navigation,
            new[] { "Quadrature-GPIO", "CAN-Odometry" }, new[] { "GPIO", "CAN" }, "HydRust Embedded + Hydronom.Simulation",
            new(true, true, false, false, false, false, false),
            "UGV wheel traction/slip modeled in simulation; physical timer/quadrature driver belongs on HydRust MCU.");

        // --- 2. ENVIRONMENTAL PERCEPTION (6) ---
        Add("lidar", "2D / 1D LiDAR", SensorFamilyDomain.EnvironmentalPerception,
            new[] { "TFmini-S", "TCP-External", "RPLIDAR-Evaluated" }, new[] { "UART", "USB-Serial", "Ethernet", "TCP" }, "Hydronom.Core + Hydronom.Runtime",
            new(true, true, true, true, true, false, false),
            "TFmini-S 1D UART rangefinder driver verified L2/L3; 2D SimLidar + TCP ingress verified; physical 2D RPLIDAR scan protocol evaluated only.");

        Add("camera", "Monocular Camera", SensorFamilyDomain.EnvironmentalPerception,
            new[] { "USB-UVC", "CSI", "RTSP" }, new[] { "USB", "CSI", "Ethernet" }, "External Perception / Studio",
            new(true, false, false, false, false, false, false),
            "Connection contract defined; native video capture/CV pipeline sits outside deterministic C# Core.");

        Add("stereo_camera", "Stereo Depth Camera", SensorFamilyDomain.EnvironmentalPerception,
            new[] { "USB3-Depth", "Ethernet-Depth" }, new[] { "USB", "Ethernet" }, "External Perception",
            new(true, false, false, false, false, false, false),
            "Contract defined only; no native stereo depth driver implemented.");

        Add("radar", "Marine / mmWave Radar", SensorFamilyDomain.EnvironmentalPerception,
            new[] { "Ethernet-NMEA", "CAN-Radar" }, new[] { "Ethernet", "CAN" }, "Hydronom.Core (Contract)",
            new(true, false, false, false, false, false, false),
            "Vehicle sensor profile contract defined; no radar waveform/track parser implemented.");

        Add("ultrasonic", "Ultrasonic Rangefinder", SensorFamilyDomain.EnvironmentalPerception,
            new[] { "UART-Distance", "PWM-Echo" }, new[] { "UART", "GPIO", "I2C" }, "HydRust Embedded",
            new(true, false, false, false, false, false, false),
            "Contract defined; physical trigger/echo timing owned by HydRust MCU.");

        Add("sonar", "Underwater Sonar / Echosounder", SensorFamilyDomain.EnvironmentalPerception,
            new[] { "NMEA-DBT", "Ping1D-Evaluated" }, new[] { "UART", "RS485", "Ethernet" }, "Hydronom.Simulation + Hydronom.Core",
            new(true, true, false, false, false, false, false),
            "Acoustic obstacle/range modeled in UUV simulation; physical sonar framing not yet implemented.");

        // --- 3. MARINE AND UNDERWATER (6) ---
        Add("pressure_sensor", "Hydrostatic Pressure Sensor", SensorFamilyDomain.MarineAndUnderwater,
            new[] { "MS5837-I2C" }, new[] { "I2C", "SPI", "ADC" }, "Hydronom.Core (HAL) + HydRust",
            new(true, true, true, false, true, false, false),
            "TE MS5837 PROM CRC-4 + 2nd-order compensation verified over virtual I2C bus; physical I2C hardware NOT_VERIFIED.");

        Add("depth_sensor", "Subsea Depth Sensor", SensorFamilyDomain.MarineAndUnderwater,
            new[] { "MS5837-I2C" }, new[] { "I2C", "UART" }, "Hydronom.Core + Hydronom.Runtime",
            new(true, true, true, false, true, false, false),
            "Ms5837DepthSensorBackend computes hydrostatic depth & emits DepthSampleData; SimDepth verified; L4 hardware NOT_VERIFIED.");

        Add("dvl", "Doppler Velocity Log (DVL)", SensorFamilyDomain.MarineAndUnderwater,
            new[] { "DVL-Serial-Planned" }, new[] { "UART", "RS232", "Ethernet" }, "Hydronom.Runtime (Sim)",
            new(true, true, false, false, false, false, false),
            "SimDvlSensorBackend verified in Runtime; physical Water Linked A50 / Teledyne PD0 driver not implemented.");

        Add("water_temperature", "Water Temperature Sensor", SensorFamilyDomain.MarineAndUnderwater,
            new[] { "MS5837-I2C" }, new[] { "I2C", "1-Wire" }, "Hydronom.Core (HAL) + HydRust",
            new(true, false, true, false, true, false, false),
            "Compensated water temperature decoded directly from MS5837-30BA/02BA; L4 physical hardware NOT_VERIFIED.");

        Add("current_meter", "Water Current Velocity Sensor", SensorFamilyDomain.MarineAndUnderwater,
            new[] { "ADCP-Planned" }, new[] { "RS232", "RS485" }, "Hydronom.Simulation",
            new(true, true, false, false, false, false, false),
            "Dynamic ocean current field modeled in Simulation; physical ADCP driver not implemented.");

        Add("water_ingress", "Hull Water Ingress / Leak Sensor", SensorFamilyDomain.MarineAndUnderwater,
            new[] { "GPIO-Digital-Interrupt" }, new[] { "GPIO", "CAN" }, "HydRust Embedded",
            new(true, false, false, false, false, false, false),
            "Safety fault contract & priority shedding defined; physical moisture GPIO interrupt owned by HydRust MCU.");

        // --- 4. POWER AND SYSTEM HEALTH (7) ---
        Add("bms", "Battery Management System (BMS)", SensorFamilyDomain.PowerAndSystemHealth,
            new[] { "SMBus", "CAN-BMS", "UART-BMS" }, new[] { "CAN", "I2C", "UART" }, "Hydronom.Simulation + HydRust",
            new(true, true, false, false, false, false, false),
            "BatteryModel SoC/Wh/voltage modeled in Simulation; physical Smart-BMS CAN/SMBus driver not yet implemented.");

        Add("voltage_sensor", "Bus Voltage Monitor", SensorFamilyDomain.PowerAndSystemHealth,
            new[] { "INA226-I2C" }, new[] { "I2C", "ADC" }, "Hydronom.Core (HAL) + HydRust",
            new(true, true, true, false, true, false, false),
            "TI INA226 1.25 mV/LSB bus voltage register driver verified on virtual I2C bus; physical hardware NOT_VERIFIED.");

        Add("current_sensor", "Shunt Current Monitor", SensorFamilyDomain.PowerAndSystemHealth,
            new[] { "INA226-I2C" }, new[] { "I2C", "ADC" }, "Hydronom.Core (HAL) + HydRust",
            new(true, true, true, false, true, false, false),
            "TI INA226 shunt/current calibration register driver verified on virtual I2C bus; physical hardware NOT_VERIFIED.");

        Add("power_sensor", "Electrical Power Monitor", SensorFamilyDomain.PowerAndSystemHealth,
            new[] { "INA226-I2C" }, new[] { "I2C" }, "Hydronom.Core (HAL) + HydRust",
            new(true, true, true, false, true, false, false),
            "TI INA226 power register & W/Wh calculation verified on virtual I2C bus; physical hardware NOT_VERIFIED.");

        Add("temperature_sensor", "System / Board Temperature Sensor", SensorFamilyDomain.PowerAndSystemHealth,
            new[] { "WitMotion-WT901", "BMP280-I2C", "MS5837-I2C", "TFmini-S" }, new[] { "UART", "I2C" }, "Hydronom.Core",
            new(true, false, true, true, true, false, false),
            "Temperature decoded across WT901, BMP280, MS5837, and TFmini-S drivers; standalone thermistor ADC driver in HydRust.");

        Add("motor_rpm", "Motor / Thruster RPM Sensor", SensorFamilyDomain.PowerAndSystemHealth,
            new[] { "HydroLink-HR2-Virtual", "DShot-Telemetry-Planned" }, new[] { "UART", "CAN" }, "HydRust Embedded + Runtime",
            new(true, true, false, false, false, false, false),
            "Virtual RPM telemetry verified via ActuatorManager/HydRust; physical Hall/ESC RPM capture not verified on hardware.");

        Add("esc_telemetry", "ESC Telemetry Channel", SensorFamilyDomain.PowerAndSystemHealth,
            new[] { "HydroLink-HR2-Virtual", "KISS-UART", "CAN-ESC" }, new[] { "UART", "CAN" }, "HydRust Embedded + Runtime",
            new(true, true, false, false, false, false, false),
            "Virtual ESC health mask/current/thrust verified across HydroLink HR/2; physical ESC telemetry wire parser pending on HydRust.");
    }

    private void Add(
        string id,
        string name,
        SensorFamilyDomain domain,
        IReadOnlyList<string> protocols,
        IReadOnlyList<string> buses,
        string owner,
        SensorSupportMatrix support,
        string evidence)
    {
        _entries[id] = new UniversalSensorEntry(id, name, domain, protocols, buses, owner, support, evidence);
    }
}
