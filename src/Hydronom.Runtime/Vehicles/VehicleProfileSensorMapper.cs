using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Simulation.Truth;
using Hydronom.Core.Time;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Sensors;
using Hydronom.Runtime.Sensors.Backends.Common;
using Hydronom.Runtime.Sensors.Backends.Sim;
using Hydronom.Runtime.Sensors.Faults;
using Hydronom.Runtime.Sensors.Runtime;
using Hydronom.Runtime.Sensors.Sim;
using Hydronom.Runtime.World.Runtime;

namespace Hydronom.Runtime.Vehicles
{
    /// <summary>
    /// Aktif VehicleProfile.Sensors tanımından çözümlenmiş Runtime sensör kurulum sözleşmesi.
    /// </summary>
    public sealed record VehicleProfileSensorBinding(
        string ProfileId,
        string VehicleId,
        SensorRuntimeOptions Options,
        SimImuSensorOptions? ImuOptions,
        SimGpsSensorOptions? GpsOptions,
        SimDepthSensorOptions? DepthOptions,
        SimLidarBackendOptions? LidarOptions,
        IReadOnlyList<string> ActiveSensorIds,
        string? ImuMountId = null,
        string? GpsMountId = null,
        string? DepthMountId = null,
        string? LidarMountId = null)
    {
        public SimDvlSensorOptions? DvlOptions { get; init; }
        public string? DvlMountId { get; init; }
    }

    /// <summary>
    /// VehicleProfile.Sensors yapılandırmasını platformdan bağımsız biçimde gerçek Runtime sensör kurulumuna bağlar.
    /// </summary>
    public static class VehicleProfileSensorMapper
    {
        public static VehicleProfileSensorBinding Resolve(
            VehicleProfile profile,
            double staleSampleMs = 2_000.0,
            int? randomSeedBase = null,
            bool forceEnableLidar = false)
        {
            ArgumentNullException.ThrowIfNull(profile);
            VehicleProfileValidator.ValidateAndThrow(profile);

            if (!double.IsFinite(staleSampleMs) || staleSampleMs <= 0.0)
                throw new ArgumentOutOfRangeException(nameof(staleSampleMs), "staleSampleMs must be finite and positive.");

            var sensors = profile.Sensors;
            var enabled = sensors.Enabled;

            var imuMount = enabled
                ? FindPrimary(sensors, VehicleSensorKind.Imu, VehicleSensorKind.Gyroscope, VehicleSensorKind.Accelerometer)
                : null;
            var gpsMount = enabled
                ? FindPrimary(sensors, VehicleSensorKind.Gps, VehicleSensorKind.Gnss, VehicleSensorKind.RtkGps)
                : null;
            var depthMount = enabled
                ? FindPrimary(sensors, VehicleSensorKind.DepthSensor, VehicleSensorKind.PressureSensor)
                : null;
            var lidarMount = enabled
                ? FindPrimary(sensors, VehicleSensorKind.Lidar, VehicleSensorKind.Sonar, VehicleSensorKind.ImagingSonar)
                : null;

            var dvlMount = enabled ? FindPrimary(sensors, VehicleSensorKind.Dvl) : null;

            var enableImu = imuMount is not null;
            var enableGps = gpsMount is not null;
            var enableDepth = depthMount is not null;
            var enableLidar = lidarMount is not null || forceEnableLidar;
            var enableCamera = enabled && sensors.HasCamera;

            var runtimeOptions = SensorRuntimeOptions.Default();
            runtimeOptions.Mode = SensorRuntimeMode.CSharpPrimary;
            runtimeOptions.StaleSampleMs = staleSampleMs;
            runtimeOptions.EnableImu = enableImu;
            runtimeOptions.EnableGps = enableGps;
            runtimeOptions.EnableDepth = enableDepth;
            runtimeOptions.EnableDvl = dvlMount is not null;
            runtimeOptions.EnableLidar = enableLidar;
            runtimeOptions.EnableCamera = enableCamera;
            runtimeOptions.EnableDefaultSimSensors = enableImu || enableGps || enableDepth || enableLidar || dvlMount is not null;

            SimImuSensorOptions? imuOptions = null;
            if (imuMount is not null)
            {
                imuOptions = SimImuSensorOptions.Default();
                imuOptions.Source = ResolveSource(imuMount, "sim_imu");
                imuOptions.FrameId = "base_link";
                imuOptions.RateHz = ResolveRateHz(imuMount, 100.0);
                imuOptions.CalibrationId = $"{profile.ProfileId}:{imuMount.Id}";
                imuOptions.RandomSeed = randomSeedBase.HasValue ? randomSeedBase.Value + 1 : null;
                imuOptions = imuOptions.CloneValidated();
            }

            SimGpsSensorOptions? gpsOptions = null;
            if (gpsMount is not null)
            {
                gpsOptions = SimGpsSensorOptions.Default();
                gpsOptions.Source = ResolveSource(gpsMount, "sim_gps");
                gpsOptions.FrameId = "map";
                gpsOptions.RateHz = ResolveRateHz(gpsMount, 5.0);
                // The antenna of a vehicle that dives has no signal below the surface.
                if (profile.Simulation.Medium == Hydronom.Core.Simulation.Environment.SimMediumKind.Underwater)
                    gpsOptions.MaxAntennaDepthMeters = 0.35;
                gpsOptions.CalibrationId = $"{profile.ProfileId}:{gpsMount.Id}";
                gpsOptions.RandomSeed = randomSeedBase.HasValue ? randomSeedBase.Value + 2 : null;
                gpsOptions = gpsOptions.CloneValidated();
            }

            SimDepthSensorOptions? depthOptions = null;
            if (depthMount is not null)
            {
                depthOptions = SimDepthSensorOptions.Default();
                depthOptions.Source = ResolveSource(depthMount, "sim_depth");
                depthOptions.FrameId = "depth_link";
                depthOptions.RateHz = ResolveRateHz(depthMount, 20.0);
                depthOptions.CalibrationId = $"{profile.ProfileId}:{depthMount.Id}";
                bool isBaroAltitude =
                    profile.Simulation.Medium == Hydronom.Core.Simulation.Environment.SimMediumKind.Air ||
                    (depthMount.Kind == VehicleSensorKind.PressureSensor &&
                     depthMount.Tags.TryGetValue("role", out var role) &&
                     role.Equals("altitude", StringComparison.OrdinalIgnoreCase));
                depthOptions.MeasureAltitude = isBaroAltitude;
                depthOptions.RandomSeed = randomSeedBase.HasValue ? randomSeedBase.Value + 3 : null;
                depthOptions = depthOptions.CloneValidated();
            }

            SimLidarBackendOptions? lidarOptions = null;
            if (enableLidar)
            {
                lidarOptions = SimLidarBackendOptions.Default();
                lidarOptions.SensorId = lidarMount is not null ? lidarMount.Id : "lidar0";
                lidarOptions.Source = lidarMount is not null ? ResolveSource(lidarMount, "sim_lidar") : "sim_lidar";
                lidarOptions.FrameId = "lidar_link";
                lidarOptions.RateHz = lidarMount is not null ? ResolveRateHz(lidarMount, 10.0) : 10.0;
                if (lidarMount is not null && lidarMount.RangeM > lidarOptions.RangeMinMeters)
                    lidarOptions.RangeMaxMeters = lidarMount.RangeM;
                if (lidarMount is not null && lidarMount.FieldOfViewDeg > 0.0 && lidarMount.FieldOfViewDeg <= 360.0)
                    lidarOptions.FovDeg = lidarMount.FieldOfViewDeg;
                lidarOptions.CalibrationId = lidarMount is not null
                    ? $"{profile.ProfileId}:{lidarMount.Id}"
                    : $"{profile.ProfileId}:sim_lidar";
                lidarOptions.RandomSeed = randomSeedBase.HasValue ? randomSeedBase.Value + 4 : null;
                lidarOptions = lidarOptions.CloneValidated();
            }

            var activeIds = enabled
                ? sensors.ActiveSensors.Select(s => s.Id).ToArray()
                : Array.Empty<string>();

            return new VehicleProfileSensorBinding(
                ProfileId: profile.ProfileId.Trim(),
                VehicleId: profile.VehicleId.Trim(),
                Options: runtimeOptions,
                ImuOptions: imuOptions,
                GpsOptions: gpsOptions,
                DepthOptions: depthOptions,
                LidarOptions: lidarOptions,
                ActiveSensorIds: activeIds,
                ImuMountId: imuMount?.Id,
                GpsMountId: gpsMount?.Id,
                DepthMountId: depthMount?.Id,
                LidarMountId: lidarMount?.Id)
            {
                DvlMountId = dvlMount?.Id,
                DvlOptions = dvlMount is null ? null : new(ResolveSource(dvlMount, "sim_dvl"), $"{profile.ProfileId}:{dvlMount.Id}",
                    ResolveRateHz(dvlMount, 8.0), dvlMount.RangeM > 0 ? dvlMount.RangeM : 50.0, randomSeedBase.HasValue ? randomSeedBase.Value + 5 : null)
            };
        }

        public static CSharpSensorRuntime BuildSensorRuntime(
            VehicleProfile profile,
            IPhysicsTruthProvider truthProvider,
            RuntimeWorldModel? worldModel = null,
            ITimeSource? timeSource = null,
            double staleSampleMs = 2_000.0,
            int? randomSeedBase = null,
            bool forceEnableLidar = false,
            SensorFaultScheduleConfig? faultSchedule = null,
            SensorFaultAuditRecorder? faultAudit = null,
            SimSurroundings? surroundings = null)
        {
            ArgumentNullException.ThrowIfNull(truthProvider);
            var binding = Resolve(profile, staleSampleMs, randomSeedBase, forceEnableLidar);
            return BuildSensorRuntime(binding, truthProvider, worldModel, timeSource, faultSchedule, faultAudit, surroundings);
        }

        public static CSharpSensorRuntime BuildSensorRuntime(
            VehicleProfileSensorBinding binding,
            IPhysicsTruthProvider truthProvider,
            RuntimeWorldModel? worldModel = null,
            ITimeSource? timeSource = null,
            SensorFaultScheduleConfig? faultSchedule = null,
            SensorFaultAuditRecorder? faultAudit = null,
            SimSurroundings? surroundings = null)
        {
            ArgumentNullException.ThrowIfNull(binding);
            ArgumentNullException.ThrowIfNull(truthProvider);

            var resolvedTimeSource = timeSource ?? SystemTimeSource.Shared;
            var registry = new SensorBackendRegistry();

            if (binding.ImuOptions is { } imuOptions)
            {
                imuOptions.Surroundings = surroundings;
                registry.Register(
                    key: "sim_imu",
                    factory: _ => FaultInjectingSensorBackend.WrapIfTargeted(
                        new SimImuSensor(
                            options: imuOptions,
                            clock: new SimSensorClock(resolvedTimeSource),
                            truthProvider: truthProvider),
                        resolvedTimeSource,
                        faultSchedule,
                        faultAudit,
                        binding.ImuMountId));
            }

            if (binding.GpsOptions is { } gpsOptions)
            {
                gpsOptions.Surroundings = surroundings;
                registry.Register(
                    key: "sim_gps",
                    factory: _ => FaultInjectingSensorBackend.WrapIfTargeted(
                        new SimGpsSensor(
                            options: gpsOptions,
                            clock: new SimSensorClock(resolvedTimeSource),
                            truthProvider: truthProvider),
                        resolvedTimeSource,
                        faultSchedule,
                        faultAudit,
                        binding.GpsMountId));
            }

            if (binding.DepthOptions is { } depthOptions)
            {
                registry.Register(
                    key: "sim_depth",
                    factory: _ => FaultInjectingSensorBackend.WrapIfTargeted(
                        new SimDepthSensor(
                            options: depthOptions,
                            clock: new SimSensorClock(resolvedTimeSource),
                            truthProvider: truthProvider),
                        resolvedTimeSource,
                        faultSchedule,
                        faultAudit,
                        binding.DepthMountId));
            }

            if (binding.DvlOptions is { } dvlOptions)
            {
                registry.Register("sim_dvl", _ => FaultInjectingSensorBackend.WrapIfTargeted(
                    new SimDvlSensor(dvlOptions, new SimSensorClock(resolvedTimeSource), truthProvider, surroundings ?? new SimSurroundings(-100.0)),
                    resolvedTimeSource, faultSchedule, faultAudit, binding.DvlMountId));
            }

            if (binding.LidarOptions is { } lidarOptions)
            {
                registry.Register(
                    key: "sim_lidar",
                    factory: _ => FaultInjectingSensorBackend.WrapIfTargeted(
                        new SimLidarBackend(
                            options: lidarOptions,
                            clock: new SimSensorClock(resolvedTimeSource),
                            truthProvider: truthProvider,
                            worldModel: worldModel),
                        resolvedTimeSource,
                        faultSchedule,
                        faultAudit,
                        binding.LidarMountId));
            }

            return new SensorRuntimeBuilder(registry).BuildCSharpPrimary(binding.Options, resolvedTimeSource);
        }

        private static VehicleSensorMount? FindPrimary(VehicleSensorProfile profile, params VehicleSensorKind[] kinds)
        {
            return profile.ActiveSensors
                .Where(s => kinds.Contains(s.Kind))
                .OrderByDescending(s => s.IsPrimary)
                .ThenByDescending(s => s.UpdateRateHz)
                .FirstOrDefault();
        }

        private static string ResolveSource(VehicleSensorMount mount, string fallback)
        {
            if (!string.IsNullOrWhiteSpace(mount.SourceName))
                return mount.SourceName.Trim();
            if (!string.IsNullOrWhiteSpace(mount.Id))
                return mount.Id.Trim();
            return fallback;
        }

        private static double ResolveRateHz(VehicleSensorMount mount, double fallback)
        {
            return double.IsFinite(mount.UpdateRateHz) && mount.UpdateRateHz > 0.0
                ? mount.UpdateRateHz
                : fallback;
        }
    }
}
