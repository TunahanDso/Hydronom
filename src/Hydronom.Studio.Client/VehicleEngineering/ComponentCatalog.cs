using Hydronom.Contracts;

namespace Hydronom.Studio.Client.VehicleEngineering;

/// <summary>Template entry in the extensible vehicle component catalog. Instantiating snapshots all values into the project.</summary>
public sealed record CatalogComponentEntry(
    string CatalogId,
    string Version,
    ComponentCategory Category,
    string NameTr,
    string NameEn,
    string SummaryTr,
    string SummaryEn,
    ValueProvenance DefaultProvenance,
    Func<string, string, EngineeringComponent> CreateInstance);

/// <summary>
/// Extensible engineering component catalog covering hull, payload, battery, thruster, ESC, compute, IMU, GNSS, camera,
/// LiDAR, sonar, and communications. All built-in entries are explicitly labelled SampleAssumption so unverified
/// examples are never presented as certified manufacturer specifications.
/// </summary>
public sealed class VehicleComponentCatalog
{
    private readonly List<CatalogComponentEntry> _entries = [];

    public VehicleComponentCatalog()
    {
        RegisterBuiltInSamples();
    }

    public IReadOnlyList<CatalogComponentEntry> Entries => _entries;

    public IReadOnlyList<CatalogComponentEntry> ByCategory(ComponentCategory category) =>
        _entries.Where(e => e.Category == category).ToArray();

    public CatalogComponentEntry? Find(string catalogId) =>
        _entries.FirstOrDefault(e => string.Equals(e.CatalogId, catalogId, StringComparison.OrdinalIgnoreCase));

    /// <summary>Allows teams to add or replace entries without silently modifying previously saved projects.</summary>
    public void RegisterOrReplace(CatalogComponentEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        int idx = _entries.FindIndex(e => string.Equals(e.CatalogId, entry.CatalogId, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0) _entries[idx] = entry;
        else _entries.Add(entry);
    }

    public EngineeringComponent Instantiate(string catalogId, string uniqueComponentId, string? customName = null, Vector3SiV1? positionM = null)
    {
        var entry = Find(catalogId) ?? throw new InvalidOperationException($"Unknown catalog component '{catalogId}'.");
        var created = entry.CreateInstance(uniqueComponentId, string.IsNullOrWhiteSpace(customName) ? entry.NameEn : customName.Trim());
        return positionM is { } p ? created with { PositionM = p } : created;
    }

    private static TrackedScalar SampleKg(double kg, string note = "Generic sample assumption") =>
        new(kg, "kg", ValueProvenance.SampleAssumption, note);

    private static TrackedScalar SampleW(double w, string note = "Generic sample assumption") =>
        new(w, "W", ValueProvenance.SampleAssumption, note);

    private void RegisterBuiltInSamples()
    {
        const string v = "1.0.0-sample";

        RegisterOrReplace(new(
            "hull_usv_twin_catamaran_130", v, ComponentCategory.Hull,
            "USV Katamaran Gövde (1.30 m Örnek)", "USV Catamaran Hull (1.30 m Sample)",
            "İki gövdeli su üstü gövde kabuğu; prizmatik yaklaşık hidrostatik ve örnek sürükleme katsayıları.",
            "Twin-hull surface vessel shell with prismatic hydrostatic approximation and sample drag coefficients.",
            ValueProvenance.SampleAssumption,
            (id, name) => new(
                id, name, ComponentCategory.Hull, "hull_usv_twin_catamaran_130", v, true, false,
                SampleKg(8.5, "Empty hull shell mass (sample assumption)"),
                new(1.30, 0.72, 0.34), new(0, 0, -0.02), new(0, 0, 0), new(0, 0, 0),
                InertiaApproximationKind.SolidBox,
                MountNote: "Primary structural hull shell; body origin at geometric reference.",
                Hull: new HullHydroSpec(
                    FluidDensityKgM3: 1000.0,
                    WaterplaneAreaM2: 0.42,
                    MaxSubmergedVolumeM3: 0.045,
                    CenterOfBuoyancyM: new(0, 0, -0.04),
                    IsPrismaticBoxApproximation: true,
                    LinearDrag: new(6.0, 18.0, 26.0),
                    QuadraticDrag: new(11.0, 35.0, 42.0),
                    AngularLinearDrag: new(1.2, 1.8, 3.2),
                    AngularQuadraticDrag: new(0.8, 1.2, 5.8),
                    AddedMassKg: new(2.0, 5.0, 5.5),
                    HydroProvenance: ValueProvenance.SampleAssumption))));

        RegisterOrReplace(new(
            "payload_generic_2kg", v, ComponentCategory.FixedPayload,
            "Sabit Faydalı Yük (2.0 kg Örnek)", "Fixed Payload Module (2.0 kg Sample)",
            "Deney veya görev ekipmanı için genel sabit kütle modülü.",
            "General fixed mass module for mission or instrumentation payload.",
            ValueProvenance.SampleAssumption,
            (id, name) => new(
                id, name, ComponentCategory.FixedPayload, "payload_generic_2kg", v, true, false,
                SampleKg(2.0), new(0.22, 0.18, 0.12), new(0, 0, 0), new(0.15, 0, 0.04), new(0, 0, 0),
                InertiaApproximationKind.SolidBox,
                MountNote: "Bolted to central equipment tray.")));

        RegisterOrReplace(new(
            "battery_4s_lipo_240wh", v, ComponentCategory.Battery,
            "LiFePO4/LiPo Batarya Paketi (240 Wh, 14.8 V Örnek)", "Battery Pack (240 Wh, 14.8 V Sample)",
            "240 Wh nominal kapasiteli, %20 rezerv varsayılan ana güç paketi.",
            "240 Wh nominal battery pack with 20% default reserve.",
            ValueProvenance.SampleAssumption,
            (id, name) => new(
                id, name, ComponentCategory.Battery, "battery_4s_lipo_240wh", v, true, false,
                SampleKg(2.4), new(0.20, 0.12, 0.08), new(0, 0, 0), new(0.05, 0, -0.04), new(0, 0, 0),
                InertiaApproximationKind.SolidBox,
                SupplyVoltageV: 14.8, BusType: "PowerBus", BusAddress: "PWR-MAIN",
                MountNote: "Low-CG waterproof battery bay.",
                Battery: new BatteryComponentSpec(240.0, 0.20, 14.8, 900.0, ValueProvenance.SampleAssumption))));

        RegisterOrReplace(new(
            "thruster_underwater_30n", v, ComponentCategory.Thruster,
            "Çift Yönlü İtici (30 N / 18 N Örnek)", "Reversible Thruster (30 N / 18 N Sample)",
            "30 N ileri, 18 N geri itkili su altı/su üstü elektrikli itici (örnek güç eğrisi ile).",
            "Reversible electric thruster rated 30 N forward / 18 N reverse with sample power estimate.",
            ValueProvenance.SampleAssumption,
            (id, name) => new(
                id, name, ComponentCategory.Thruster, "thruster_underwater_30n", v, true, false,
                SampleKg(0.45), new(0.11, 0.10, 0.10), new(0, 0, 0), new(-0.52, 0.24, -0.08), new(0, 0, 0),
                InertiaApproximationKind.SolidBox,
                NominalPowerWatts: SampleW(180.0, "Sample full-thrust electrical draw"),
                SupplyVoltageV: 14.8, BusType: "PWM", BusAddress: "pwm_1",
                MountNote: "Submerged stern thruster pod.",
                Thruster: new ThrusterComponentSpec(
                    DirectionFlu: new(1, 0, 0),
                    MaxForwardThrustN: 30.0,
                    MaxReverseThrustN: 18.0,
                    CanReverse: true,
                    Channel: "pwm_1",
                    PowerCurveKnown: true,
                    FullThrustPowerWatts: 180.0,
                    PropulsionEfficiency01: 0.85,
                    CruiseDutyCycle01: 0.35,
                    SpecProvenance: ValueProvenance.SampleAssumption))));

        RegisterOrReplace(new(
            "esc_bidirectional_40a", v, ComponentCategory.Esc,
            "Çift Yönlü ESC (40 A Örnek)", "Bidirectional ESC (40 A Sample)",
            "Fırçasız itici hız kontrolcüsü.",
            "Brushless bidirectional thruster electronic speed controller.",
            ValueProvenance.SampleAssumption,
            (id, name) => new(
                id, name, ComponentCategory.Esc, "esc_bidirectional_40a", v, true, false,
                SampleKg(0.08), new(0.07, 0.04, 0.02), new(0, 0, 0), new(-0.30, 0.12, 0.0), new(0, 0, 0),
                InertiaApproximationKind.PointMass,
                NominalPowerWatts: SampleW(3.0),
                SupplyVoltageV: 14.8, BusType: "PWM", BusAddress: "esc_1",
                MountNote: "Mounted inside electronics enclosure on heatsink plate.")));

        RegisterOrReplace(new(
            "compute_companion_sbc", v, ComponentCategory.Compute,
            "Görev Bilgisayarı (SBC Örnek)", "Onboard Autonomy Computer (Sample SBC)",
            "Hydronom Runtime çalıştıran yerleşik görev bilgisayarı.",
            "Embedded mission computer running Hydronom Runtime.",
            ValueProvenance.SampleAssumption,
            (id, name) => new(
                id, name, ComponentCategory.Compute, "compute_companion_sbc", v, true, false,
                SampleKg(0.35), new(0.12, 0.10, 0.04), new(0, 0, 0), new(0.0, 0, 0.04), new(0, 0, 0),
                InertiaApproximationKind.SolidBox,
                NominalPowerWatts: SampleW(18.0),
                SupplyVoltageV: 12.0, BusType: "Ethernet", BusAddress: "10.0.0.10",
                MountNote: "Vibration-isolated electronics tray.")));

        RegisterOrReplace(new(
            "sensor_imu_9axis", v, ComponentCategory.Imu,
            "9-Eksen IMU (100 Hz Örnek)", "9-Axis IMU (100 Hz Sample)",
            "Otonomi yönelim ve ivme sensörü.",
            "Primary attitude and inertial rate sensor required for autonomy.",
            ValueProvenance.SampleAssumption,
            (id, name) => new(
                id, name, ComponentCategory.Imu, "sensor_imu_9axis", v, true, false,
                SampleKg(0.06), new(0.05, 0.04, 0.02), new(0, 0, 0), new(0.0, 0, 0.06), new(0, 0, 0),
                InertiaApproximationKind.PointMass,
                NominalPowerWatts: SampleW(1.5),
                SupplyVoltageV: 5.0, BusType: "UART", BusAddress: "uart_imu",
                MountNote: "Rigidly aligned to body FLU axes near CG.",
                Sensor: new SensorComponentSpec("Imu", 0, 0, 100.0, true, true, "usv.imu"))));

        RegisterOrReplace(new(
            "sensor_gnss_rtk", v, ComponentCategory.Gnss,
            "GNSS / RTK Alıcı (10 Hz Örnek)", "GNSS / RTK Receiver (10 Hz Sample)",
            "Açık gökyüzü görüşlü küresel konum sensörü.",
            "Global positioning receiver with clear sky view.",
            ValueProvenance.SampleAssumption,
            (id, name) => new(
                id, name, ComponentCategory.Gnss, "sensor_gnss_rtk", v, true, false,
                SampleKg(0.14), new(0.08, 0.08, 0.04), new(0, 0, 0), new(0.0, 0, 0.24), new(0, 0, 0),
                InertiaApproximationKind.PointMass,
                NominalPowerWatts: SampleW(2.5),
                SupplyVoltageV: 5.0, BusType: "UART", BusAddress: "uart_gnss",
                MountNote: "Top mast for unobstructed sky visibility.",
                Sensor: new SensorComponentSpec("Gps", 0, 0, 10.0, true, true, "usv.gnss"))));

        RegisterOrReplace(new(
            "sensor_camera_rgb", v, ComponentCategory.Camera,
            "Ön Kamera (RGB 90° Örnek)", "Forward RGB Camera (90° FOV Sample)",
            "Optik algılama kamerası.",
            "Forward-facing optical perception camera.",
            ValueProvenance.SampleAssumption,
            (id, name) => new(
                id, name, ComponentCategory.Camera, "sensor_camera_rgb", v, true, false,
                SampleKg(0.18), new(0.07, 0.06, 0.05), new(0, 0, 0), new(0.45, 0, 0.16), new(0, 0, 0),
                InertiaApproximationKind.PointMass,
                NominalPowerWatts: SampleW(4.5),
                SupplyVoltageV: 12.0, BusType: "Ethernet", BusAddress: "10.0.0.21",
                MountNote: "Bow waterproof optical housing.",
                Sensor: new SensorComponentSpec("Camera", 90.0, 40.0, 15.0, true, false, "usv.camera"))));

        RegisterOrReplace(new(
            "sensor_lidar_2d", v, ComponentCategory.Lidar,
            "Yüzey LiDAR (240° / 35 m Örnek)", "Surface LiDAR (240° / 35 m Sample)",
            "Engel tespiti için yatay taramalı LiDAR.",
            "Horizontal scanning LiDAR for surface obstacle detection.",
            ValueProvenance.SampleAssumption,
            (id, name) => new(
                id, name, ComponentCategory.Lidar, "sensor_lidar_2d", v, true, false,
                SampleKg(0.42), new(0.09, 0.09, 0.08), new(0, 0, 0), new(0.42, 0, 0.22), new(0, 0, 0),
                InertiaApproximationKind.SolidBox,
                NominalPowerWatts: SampleW(8.0),
                SupplyVoltageV: 12.0, BusType: "Ethernet", BusAddress: "10.0.0.22",
                MountNote: "Elevated bow mast clear of deck obstructions.",
                Sensor: new SensorComponentSpec("Lidar", 240.0, 35.0, 10.0, true, false, "usv.lidar"))));

        RegisterOrReplace(new(
            "sensor_sonar_singlebeam", v, ComponentCategory.Sonar,
            "Su Altı Sonar (30° / 50 m Örnek)", "Underwater Sonar (30° / 50 m Sample)",
            "Batimetri / su altı engel sonarı.",
            "Submerged downward/forward acoustic sonar.",
            ValueProvenance.SampleAssumption,
            (id, name) => new(
                id, name, ComponentCategory.Sonar, "sensor_sonar_singlebeam", v, true, false,
                SampleKg(0.28), new(0.08, 0.08, 0.07), new(0, 0, 0), new(0.20, 0, -0.14), new(0, 90, 0),
                InertiaApproximationKind.PointMass,
                NominalPowerWatts: SampleW(3.5),
                SupplyVoltageV: 12.0, BusType: "UART", BusAddress: "uart_sonar",
                MountNote: "Submerged keel transducer.",
                Sensor: new SensorComponentSpec("Sonar", 30.0, 50.0, 5.0, false, false, "usv.sonar"))));

        RegisterOrReplace(new(
            "comms_telemetry_rf", v, ComponentCategory.Communication,
            "Telemetri Radyo Modülü (Örnek)", "Telemetry Radio Link (Sample)",
            "Yer istasyonu telemetri haberleşme modülü.",
            "Ground station telemetry radio transceiver.",
            ValueProvenance.SampleAssumption,
            (id, name) => new(
                id, name, ComponentCategory.Communication, "comms_telemetry_rf", v, true, false,
                SampleKg(0.16), new(0.09, 0.06, 0.03), new(0, 0, 0), new(-0.20, 0, 0.24), new(0, 0, 0),
                InertiaApproximationKind.PointMass,
                NominalPowerWatts: SampleW(4.0),
                SupplyVoltageV: 12.0, BusType: "UART", BusAddress: "uart_rf",
                MountNote: "Aft antenna mast separated from GNSS receiver.")));
    }
}
