using System;
using System.Globalization;
using System.IO;
using Hydronom.Runtime.Vehicles;
using Microsoft.Extensions.Configuration;

partial class Program
{
    /// <summary>
    /// Runtime config builder.
    /// appsettings.json ve Configs klasÃ¶rÃ¼ndeki tÃ¼m json dosyalarÄ±nÄ± yÃ¼kler.
    /// </summary>
    private static IConfigurationRoot BuildRuntimeConfiguration()
    {
        var cb = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true, reloadOnChange: true);

        var cfgDir = Path.Combine(AppContext.BaseDirectory, "Configs");
        if (Directory.Exists(cfgDir))
        {
            foreach (var f in Directory.EnumerateFiles(cfgDir, "*.json", SearchOption.TopDirectoryOnly).OrderBy(path => path, StringComparer.Ordinal))
                cb.AddJsonFile(Path.Combine("Configs", Path.GetFileName(f)), optional: true, reloadOnChange: true);
        }

        return cb.Build();
    }

    /// <summary>
    /// Runtime genelinde invariant culture kullanÄ±lÄ±r.
    /// Log, JSON, double parse ve komut deÄŸerlerinde virgÃ¼l/nokta karÄ±ÅŸÄ±klÄ±ÄŸÄ±nÄ± azaltÄ±r.
    /// </summary>
    private static void ConfigureRuntimeCulture()
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
    }

    /// <summary>
    /// Runtime mode ve logging seÃ§eneklerini config Ã¼zerinden okur.
    /// </summary>
    private static RuntimeOptions ReadRuntimeOptions(IConfiguration config)
    {
        bool devMode = ReadBool(config, "Runtime:DevMode", false);

        // The host executable has no accepted physical or replay execution path.
        // Fail before constructing resources, services, sockets or actuators.
        var simModeStr = config["Simulation:Mode"]?.Trim();
        if (!string.Equals(simModeStr, "Sim", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"Unsupported Simulation:Mode '{simModeStr ?? "(missing)"}'. Only Sim is supported by this runtime.");
        const bool simMode = true;

        bool allowExternalPoseOverrideInSim =
            ReadBool(config, "Simulation:AllowExternalPoseOverride", false);

        bool useSyntheticStateWhenNoExternal =
            ReadBool(config, "Runtime:UseSyntheticStateWhenNoExternal", true);

        if (ReadBool(config, "Runtime:NativeSensors:EnableTick", false))
            throw new InvalidOperationException("The native C sensor bridge has been retired.");

        var tickMs = ReadStrictDouble(config, "Runtime:TickMs", 100.0);
        if (tickMs < 10.0 || tickMs > 1_000.0)
            throw new InvalidOperationException($"Invalid Runtime:TickMs '{tickMs}'. Expected range [10, 1000] ms.");

        var sourceType = (config["SensorSource:Type"] ?? "TcpJson").Trim();
        if (!sourceType.Equals("None", StringComparison.OrdinalIgnoreCase) &&
            !sourceType.Equals("TcpJson", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Unsupported SensorSource:Type '{sourceType}'. Expected 'TcpJson' or 'None'.");

        if (sourceType.Equals("TcpJson", StringComparison.OrdinalIgnoreCase))
        {
            var sensorPort = ReadStrictInt(config, "SensorSource:TcpJson:Port", 5055);
            if (sensorPort is < 1 or > 65535)
                throw new InvalidOperationException($"Invalid SensorSource:TcpJson:Port '{sensorPort}'.");
            var freshMs = ReadStrictInt(config, "SensorSource:TcpJson:FreshMs", 300);
            if (freshMs <= 0)
                throw new InvalidOperationException($"Invalid SensorSource:TcpJson:FreshMs '{freshMs}'.");
        }

        var cmdPort = ReadStrictInt(config, "Control:CommandServer:Port", 5060);
        if (cmdPort is < 1 or > 65535)
            throw new InvalidOperationException($"Invalid Control:CommandServer:Port '{cmdPort}'.");

        ValidateVehicleIdentityConsistency(config);

        var logMode = ReadString(config, "Logging:Mode", "Compact");
        bool logVerbose = logMode.Equals("Verbose", StringComparison.OrdinalIgnoreCase);

        int loopLogEvery = ReadStrictInt(config, "Logging:LoopEvery", logVerbose ? 1 : 5);
        if (loopLogEvery < 1 || loopLogEvery > 10_000)
            throw new InvalidOperationException($"Invalid Logging:LoopEvery '{loopLogEvery}'. Expected range [1, 10000].");

        int heartbeatEvery = ReadStrictInt(config, "Logging:HeartbeatEvery", 10);
        if (heartbeatEvery < 1 || heartbeatEvery > 10_000)
            throw new InvalidOperationException($"Invalid Logging:HeartbeatEvery '{heartbeatEvery}'. Expected range [1, 10000].");

        return new RuntimeOptions(
            DevMode: devMode,
            SimMode: simMode,
            AllowExternalPoseOverrideInSim: allowExternalPoseOverrideInSim,
            UseSyntheticStateWhenNoExternal: useSyntheticStateWhenNoExternal,
            LogMode: logMode,
            LogVerbose: logVerbose,
            LoopLogEvery: loopLogEvery,
            HeartbeatEvery: heartbeatEvery
        );
    }

    private static void ValidateVehicleIdentityConsistency(IConfiguration config)
    {
        bool profileEnabled = ReadBool(config, "VehicleProfile:Enabled", false);
        bool scenarioEnabled = ReadBool(config, "ScenarioRuntime:Enabled", false);
        if (!profileEnabled || !scenarioEnabled)
            return;

        var profileVehicleId = config["VehicleProfile:VehicleId"]?.Trim();
        var scenarioVehicleId = config["ScenarioRuntime:VehicleId"]?.Trim();
        if (!string.IsNullOrWhiteSpace(profileVehicleId) &&
            !string.IsNullOrWhiteSpace(scenarioVehicleId) &&
            !string.Equals(profileVehicleId, scenarioVehicleId, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Conflicting VehicleId configuration: VehicleProfile:VehicleId='{profileVehicleId}' vs ScenarioRuntime:VehicleId='{scenarioVehicleId}'.");
        }

        var profileId = config["VehicleProfile:ProfileId"]?.Trim();
        var scenarioProfileId = config["ScenarioRuntime:VehicleProfileId"]?.Trim();
        if (!string.IsNullOrWhiteSpace(profileId) &&
            !string.IsNullOrWhiteSpace(scenarioProfileId) &&
            !string.Equals(profileId, "auto", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(scenarioProfileId, "auto", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(profileId, scenarioProfileId, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Conflicting ProfileId configuration: VehicleProfile:ProfileId='{profileId}' vs ScenarioRuntime:VehicleProfileId='{scenarioProfileId}'.");
        }
    }

    /// <summary>
    /// 6-DoF synthetic physics parametrelerini aktif VehicleProfile veya config üzerinden okur ve başlangıçta doğrular.
    ///
    /// Öncelik:
    /// - Açıkça verilmiş herhangi bir Physics:* config değeri her zaman doğrulanır (geçersiz değer başlangıçta reddedilir).
    /// - Aktif VehicleProfile varsa ve VehicleProfile:PhysicsSource != "Config" ise gerçek fizik parametreleri
    ///   VehicleProfilePhysicsResolver üzerinden seçili profilden türetilir.
    /// </summary>
    private static PhysicsOptions ReadPhysicsOptions(IConfiguration config)
    {
        double RequirePositive(string key, double fallback)
        {
            var value = ReadStrictDouble(config, key, fallback);
            if (!double.IsFinite(value) || value <= 0.0)
                throw new InvalidOperationException($"Physics configuration '{key}' must be finite and positive (got {value}).");
            return value;
        }

        double RequireNonNegative(string key, double fallback)
        {
            var value = ReadStrictDouble(config, key, fallback);
            if (!double.IsFinite(value) || value < 0.0)
                throw new InvalidOperationException($"Physics configuration '{key}' must be finite and non-negative (got {value}).");
            return value;
        }

        // Validate any explicit Physics:* config values upfront regardless of active profile.
        double massKg = RequirePositive("Physics:MassKg", 25.0);

        var inertia = new Hydronom.Core.Domain.Vec3(
            RequirePositive("Physics:Inertia:Ix", 0.2),
            RequirePositive("Physics:Inertia:Iy", 0.2),
            RequirePositive("Physics:Inertia:Iz", 0.1)
        );

        var linearDragBody = new Hydronom.Core.Domain.Vec3(
            RequireNonNegative("Physics:Drag:Linear:X", 2.0),
            RequireNonNegative("Physics:Drag:Linear:Y", 6.0),
            RequireNonNegative("Physics:Drag:Linear:Z", 6.0)
        );

        var quadraticDragBody = new Hydronom.Core.Domain.Vec3(
            RequireNonNegative("Physics:Drag:Quadratic:X", 0.25),
            RequireNonNegative("Physics:Drag:Quadratic:Y", 0.8),
            RequireNonNegative("Physics:Drag:Quadratic:Z", 0.8)
        );

        var angularLinearDragBody = new Hydronom.Core.Domain.Vec3(
            RequireNonNegative("Physics:AngularDrag:Linear:X", 0.50),
            RequireNonNegative("Physics:AngularDrag:Linear:Y", 0.50),
            RequireNonNegative("Physics:AngularDrag:Linear:Z", 1.80)
        );

        var angularQuadraticDragBody = new Hydronom.Core.Domain.Vec3(
            RequireNonNegative("Physics:AngularDrag:Quadratic:X", 0.02),
            RequireNonNegative("Physics:AngularDrag:Quadratic:Y", 0.02),
            RequireNonNegative("Physics:AngularDrag:Quadratic:Z", 0.18)
        );

        double maxSyntheticLinearSpeed = RequirePositive("Physics:MaxLinearSpeedMps", 8.0);
        double maxSyntheticAngularSpeedDeg = RequirePositive("Physics:MaxAngularSpeedDegPerSec", 220.0);

        return new PhysicsOptions(
            MassKg: massKg,
            Inertia: inertia,
            LinearDragBody: linearDragBody,
            QuadraticDragBody: quadraticDragBody,
            AngularLinearDragBody: angularLinearDragBody,
            AngularQuadraticDragBody: angularQuadraticDragBody,
            MaxSyntheticLinearSpeed: maxSyntheticLinearSpeed,
            MaxSyntheticAngularSpeedDeg: maxSyntheticAngularSpeedDeg
        );
    }

    private static PhysicsOptions ResolveEffectivePhysicsOptions(
        IConfiguration config,
        PhysicsOptions configPhysics,
        ActiveVehicleContext? activeVehicleContext)
    {
        var physicsSource = config["VehicleProfile:PhysicsSource"];
        PhysicsOptions basePhysics;
        if (activeVehicleContext?.Profile is { } profile &&
            !string.Equals(physicsSource, "Config", StringComparison.OrdinalIgnoreCase))
        {
            var resolved = VehicleProfilePhysicsResolver.Resolve(profile);
            basePhysics = new PhysicsOptions(
                MassKg: resolved.MassKg,
                Inertia: resolved.Inertia,
                LinearDragBody: resolved.LinearDragBody,
                QuadraticDragBody: resolved.QuadraticDragBody,
                AngularLinearDragBody: resolved.AngularLinearDragBody,
                AngularQuadraticDragBody: resolved.AngularQuadraticDragBody,
                MaxSyntheticLinearSpeed: resolved.MaxLinearSpeedMps,
                MaxSyntheticAngularSpeedDeg: resolved.MaxAngularSpeedDegPerSec
            );
        }
        else
        {
            basePhysics = configPhysics;
        }

        // V2.2 System Identification separation: optional hidden plant perturbation applies strictly to the
        // simulator's physics integrator in Sim mode; ActiveVehicleContext.Profile (Hydronom's known model) stays nominal!
        if (!string.Equals(config["Simulation:Mode"], "Sim", StringComparison.OrdinalIgnoreCase))
            return basePhysics;

        double massScale = ReadBoundedScale(config, "Simulation:HiddenPlant:MassScale", 0.25, 4.0);
        // Three different things make a submerged body heavier than its profile, and only the first of them leaves its weight in water as it was:
        // MassScale is water that it carries along, LoadKg is a load with the volume LoadVolumeM3 (none for ballast inside the hull), DisplacedVolumeScale changes the hull alone.
        double loadKg = ReadHidden(config, "Simulation:HiddenPlant:LoadKg", 0, 0, 1000), loadVolume = ReadHidden(config, "Simulation:HiddenPlant:LoadVolumeM3", 0, 0, 1);
        double volumeScale = ReadBoundedScale(config, "Simulation:HiddenPlant:DisplacedVolumeScale", 0.5, 2.0);
        double inertiaScale = ReadBoundedScale(config, "Simulation:HiddenPlant:InertiaScale", 0.25, 4.0);
        double linDragScale = ReadBoundedScale(config, "Simulation:HiddenPlant:LinearDragScale", 0.1, 10.0);
        double quadDragScale = ReadBoundedScale(config, "Simulation:HiddenPlant:QuadraticDragScale", 0.1, 10.0);
        double angDragScale = ReadBoundedScale(config, "Simulation:HiddenPlant:AngularDragScale", 0.1, 10.0);

        if (loadKg == 0.0 && loadVolume == 0.0 && volumeScale == 1.0 && massScale == 1.0 && inertiaScale == 1.0 && linDragScale == 1.0 && quadDragScale == 1.0 && angDragScale == 1.0)
            return basePhysics;

        double carried = activeVehicleContext?.Profile is { } body
            ? Hydronom.Core.Vehicles.Physics.VehiclePlantProfile.CarriedWaterM3(body, basePhysics.MassKg * massScale) + (volumeScale - 1) * (body.Physical.Buoyancy?.DisplacedVolumeM3 ?? 0) : 0;
        return basePhysics with
        {
            MassKg = basePhysics.MassKg * massScale + loadKg,
            AddedVolumeM3 = carried + loadVolume,
            Inertia = basePhysics.Inertia * inertiaScale,
            LinearDragBody = basePhysics.LinearDragBody * linDragScale,
            QuadraticDragBody = basePhysics.QuadraticDragBody * quadDragScale,
            AngularLinearDragBody = basePhysics.AngularLinearDragBody * angDragScale,
            AngularQuadraticDragBody = basePhysics.AngularQuadraticDragBody * angDragScale
        };
    }

    private static double ReadBoundedScale(IConfiguration config, string key, double min, double max) => ReadHidden(config, key, 1.0, min, max);

    private static double ReadHidden(IConfiguration config, string key, double unset, double min, double max)
    {
        var raw = config[key];
        if (string.IsNullOrWhiteSpace(raw)) return unset;
        if (!double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var val) ||
            !double.IsFinite(val) || val < min || val > max)
        {
            throw new InvalidOperationException($"Invalid hidden plant scale '{key}'='{raw}'. Must be in [{min}, {max}].");
        }
        return val;
    }

    /// <summary>
    /// External pose reconciliation ayarlarÄ±nÄ± config Ã¼zerinden okur.
    /// </summary>
    private static ExternalPoseOptions ReadExternalPoseOptions(
        IConfiguration config,
        RuntimeOptions runtime)
    {
        bool preferExternalCfg = ReadBool(config, "SensorSource:PreferExternal", true);

        bool preferExternal = preferExternalCfg;
        if (runtime.SimMode && !runtime.AllowExternalPoseOverrideInSim)
            preferExternal = false;

        double externalVelBlend = ClampDouble(
            ReadDouble(config, "SensorSource:ExternalPose:VelocityBlend", 0.65),
            0.0,
            1.0,
            0.65
        );

        double externalYawRateBlend = ClampDouble(
            ReadDouble(config, "SensorSource:ExternalPose:YawRateBlend", 0.70),
            0.0,
            1.0,
            0.70
        );

        bool resetVelOnExternalTeleport =
            ReadBool(config, "SensorSource:ExternalPose:ResetVelocityOnTeleport", true);

        double externalTeleportDistanceM =
            ReadDouble(config, "SensorSource:ExternalPose:TeleportDistanceM", 2.5);

        double externalTeleportYawDeg =
            ReadDouble(config, "SensorSource:ExternalPose:TeleportYawDeg", 35.0);

        return new ExternalPoseOptions(
            PreferExternalConfig: preferExternalCfg,
            PreferExternalEffective: preferExternal,
            VelocityBlend: externalVelBlend,
            YawRateBlend: externalYawRateBlend,
            ResetVelocityOnTeleport: resetVelOnExternalTeleport,
            TeleportDistanceM: externalTeleportDistanceM,
            TeleportYawDeg: externalTeleportYawDeg
        );
    }

    /// <summary>
    /// Bootstrap aşamasında okunmuş temel runtime ayarlarını konsola basar.
    /// </summary>
    private static void PrintBootstrapSummary(
        RuntimeOptions runtime,
        PhysicsOptions physics,
        ExternalPoseOptions externalPose)
    {
        Console.WriteLine("[CFG] Precedence -> appsettings.json < Configs/*.json (ordinal) < Configs/zz-*.json overrides");
        Console.WriteLine($"[CFG] Logging -> Mode={runtime.LogMode}, LoopEvery={runtime.LoopLogEvery}, HeartbeatEvery={runtime.HeartbeatEvery}");

        Console.WriteLine(
            $"[CFG] Modes -> Dev={runtime.DevMode} Sim={runtime.SimMode} " +
            $"AllowExtInSim={runtime.AllowExternalPoseOverrideInSim} " +
            $"SyntheticState={runtime.UseSyntheticStateWhenNoExternal}"
        );

        Console.WriteLine("[CFG] Obstacle Policy -> RuntimeWorldModel + ScenarioGeometryAuthority authoritative; External TCP sensor frames are merged according to source authority.");

        Console.WriteLine(
            $"[CFG] Physics -> Mass={physics.MassKg:F2}kg " +
            $"Inertia=({physics.Inertia.X:F2},{physics.Inertia.Y:F2},{physics.Inertia.Z:F2}) " +
            $"LinDrag=({physics.LinearDragBody.X:F2},{physics.LinearDragBody.Y:F2},{physics.LinearDragBody.Z:F2}) " +
            $"QuadDrag=({physics.QuadraticDragBody.X:F2},{physics.QuadraticDragBody.Y:F2},{physics.QuadraticDragBody.Z:F2})"
        );

        Console.WriteLine(
            $"[CFG] AngularDrag -> Lin=({physics.AngularLinearDragBody.X:F2},{physics.AngularLinearDragBody.Y:F2},{physics.AngularLinearDragBody.Z:F2}) " +
            $"Quad=({physics.AngularQuadraticDragBody.X:F2},{physics.AngularQuadraticDragBody.Y:F2},{physics.AngularQuadraticDragBody.Z:F2}) " +
            $"MaxLinSpeed={physics.MaxSyntheticLinearSpeed:F2}m/s " +
            $"MaxAngSpeed={physics.MaxSyntheticAngularSpeedDeg:F1}deg/s"
        );

        Console.WriteLine(
            $"[CFG] ExternalPose -> VelBlend={externalPose.VelocityBlend:F2} " +
            $"YawRateBlend={externalPose.YawRateBlend:F2} " +
            $"ResetOnTeleport={externalPose.ResetVelocityOnTeleport} " +
            $"TeleportDist={externalPose.TeleportDistanceM:F2}m " +
            $"TeleportYaw={externalPose.TeleportYawDeg:F1}deg"
        );

        if (runtime.SimMode && !runtime.AllowExternalPoseOverrideInSim && externalPose.PreferExternalConfig)
            Console.WriteLine("[CFG] PreferExternal -> Sim/Hybrid mod: DISABLED (Simulation:AllowExternalPoseOverride=false).");
        else
            Console.WriteLine($"[CFG] PreferExternal -> {externalPose.PreferExternalEffective} (cfg={externalPose.PreferExternalConfig}, simMode={runtime.SimMode}, allowInSim={runtime.AllowExternalPoseOverrideInSim})");
    }
}
