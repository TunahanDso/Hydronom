using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Hydronom.Core.Domain;
using Hydronom.Core.Fusion.Estimation;
using Hydronom.Core.Fusion.Models;
using Hydronom.Core.Perception.Localization;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Common.Quality;
using Hydronom.Core.Sensors.Common.Timing;
using Hydronom.Core.Sensors.Depth.Models;
using Hydronom.Core.Sensors.Dvl.Models;
using Hydronom.Core.Sensors.Encoder.Models;
using Hydronom.Core.Sensors.Gps.Models;
using Hydronom.Core.Sensors.Imu.Models;
using Hydronom.Runtime.FusionRuntime;
using Hydronom.Simulation.Perception;
using Xunit;

namespace Hydronom.Runtime.Tests;

/// <summary>
/// P13.2 Section 7: Comparative GNSS-Outage Localization Campaign across Modes A/B/C/D
/// (5, 15, 30, 60, 120, and 300 s outages) for DERUN (UUV), ARAZİ (UGV), MAVERA (USV), and DEMİRAĞ (VTOL)
/// using paired deterministic seeds through the real Hydronom.Runtime.StateEstimatorRunner.
/// </summary>
public sealed class P13LocalizationOutageCampaignTests
{
    private static readonly DateTime BaseUtc = new(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);
    private static readonly int[] OutageDurationsS = { 5, 15, 30, 60, 120, 300 };
    private static readonly int[] PairedSeeds = { 21001, 21097, 21193, 21289, 21385 };
    private static readonly string[] VehicleFamilies = { "DERUN", "ARAZI", "MAVERA", "DEMIRAG" };

    private sealed record LocalizationRunRow(
        string VehicleFamily,
        string ModeCode,
        int OutageSeconds,
        int Seed,
        double? PositionRmseM,
        double? MaxPositionErrorM,
        double? HeadingErrorDeg,
        double? VelocityErrorMps,
        double? DriftRateMps,
        double? ReacquisitionTimeS,
        double EstimateAvailability01,
        double? CovarianceConsistencyRate01,
        double CpuTimeMs,
        double MemoryAllocatedKb,
        double ProcessingLatencyMs,
        long RejectedFaultyMeasurements);

    [Fact]
    public void ComparativeGnssOutageCampaign_ModesABCD_5To300Seconds_DemonstratesAidedAndSupervisedAdvantage()
    {
        var world = new ConfluenceReferenceWorld();
        var modes = new[]
        {
            ("A_GnssImu", RuntimeLocalizationMode.GnssImuBaseline),
            ("B_InertialOnly", RuntimeLocalizationMode.InertialOnly),
            ("C_PlatformAided", RuntimeLocalizationMode.PlatformAidedDeadReckoning),
            ("D_HealthSupervised", RuntimeLocalizationMode.HealthAndCovarianceSupervised)
        };

        var rows = new List<LocalizationRunRow>(480);

        foreach (string family in VehicleFamilies)
        {
            foreach (int outageS in OutageDurationsS)
            {
                foreach (int seed in PairedSeeds)
                {
                    foreach (var (modeCode, modeEnum) in modes)
                    {
                        rows.Add(ExecuteOutageRun(world, family, modeCode, modeEnum, outageS, seed));
                    }
                }
            }
        }

        Assert.Equal(480, rows.Count);

        // 1. Mode A (GpsImuStateEstimator) MUST honestly return 0% availability during GNSS outage (never fabricates position!)
        var modeARows = rows.Where(r => r.ModeCode == "A_GnssImu").ToArray();
        Assert.All(modeARows, r =>
        {
            Assert.Equal(0.0, r.EstimateAvailability01, 6);
            Assert.Null(r.PositionRmseM);
            Assert.Null(r.CovarianceConsistencyRate01);
        });

        // 2. Modes B/C/D provide continuous outage localization (availability == 1.0)
        Assert.All(rows.Where(r => r.ModeCode != "A_GnssImu"), r => Assert.Equal(1.0, r.EstimateAvailability01, 6));

        // 3. On 60s..300s outages across all 4 families, Platform-Aided (C) and Health-Supervised (D)
        //    achieve strictly lower mean Position RMSE than Inertial-Only (B)!
        foreach (string family in VehicleFamilies)
        {
            double rmseB = rows.Where(r => r.VehicleFamily == family && r.ModeCode == "B_InertialOnly" && r.OutageSeconds >= 60).Average(r => r.PositionRmseM!.Value);
            double rmseD = rows.Where(r => r.VehicleFamily == family && r.ModeCode == "D_HealthSupervised" && r.OutageSeconds >= 60).Average(r => r.PositionRmseM!.Value);
            Assert.True(rmseD < rmseB * 0.45,
                $"{family} 60-300s outage: Mode D ({rmseD:F2}m) must strongly beat Mode B inertial-only ({rmseB:F2}m).");
        }

        // 4. Mode D rejects injected transient sensor faults (patinaj / DVL spike / VO spike) and outperforms un-gated Mode C!
        double overallC = rows.Where(r => r.ModeCode == "C_PlatformAided" && r.OutageSeconds >= 30).Average(r => r.PositionRmseM!.Value);
        double overallD = rows.Where(r => r.ModeCode == "D_HealthSupervised" && r.OutageSeconds >= 30).Average(r => r.PositionRmseM!.Value);
        long totalRejectedD = rows.Where(r => r.ModeCode == "D_HealthSupervised").Sum(r => r.RejectedFaultyMeasurements);
        Assert.True(totalRejectedD > 0, "Mode D must actively reject injected transient sensor faults via Mahalanobis/health gating.");
        Assert.True(overallD <= overallC, $"Mode D ({overallD:F2}m) should be <= un-gated Mode C ({overallC:F2}m) under transient faults.");

        if (string.Equals(System.Environment.GetEnvironmentVariable("HYDRONOM_EXPORT_P13_ARTIFACTS"), "1", StringComparison.Ordinal))
        {
            string repoRoot = LocateRepoRoot();
            string outDir = Path.Combine(repoRoot, "docs", "architecture", "p13");
            Directory.CreateDirectory(outDir);

            // Export 480-row CSV
            var csv = new StringBuilder();
            csv.AppendLine("vehicle_family,mode,outage_s,seed,position_rmse_m,max_position_error_m,heading_error_deg,velocity_error_mps,drift_rate_mps,reacquisition_time_s,estimate_availability,covariance_consistency_rate,cpu_time_ms,memory_allocated_kb,processing_latency_ms,rejected_faults");
            foreach (var r in rows)
            {
                csv.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0},{1},{2},{3},{4},{5},{6},{7},{8},{9},{10:F4},{11},{12:F4},{13:F2},{14:F4},{15}",
                    r.VehicleFamily, r.ModeCode, r.OutageSeconds, r.Seed,
                    ConfusionMatrixSnapshot.FormatMetric(r.PositionRmseM),
                    ConfusionMatrixSnapshot.FormatMetric(r.MaxPositionErrorM),
                    ConfusionMatrixSnapshot.FormatMetric(r.HeadingErrorDeg),
                    ConfusionMatrixSnapshot.FormatMetric(r.VelocityErrorMps),
                    ConfusionMatrixSnapshot.FormatMetric(r.DriftRateMps),
                    ConfusionMatrixSnapshot.FormatMetric(r.ReacquisitionTimeS),
                    r.EstimateAvailability01,
                    ConfusionMatrixSnapshot.FormatMetric(r.CovarianceConsistencyRate01),
                    r.CpuTimeMs, r.MemoryAllocatedKb, r.ProcessingLatencyMs, r.RejectedFaultyMeasurements));
            }
            File.WriteAllText(Path.Combine(outDir, "P13_LOCALIZATION_OUTAGE_METRICS.csv"), csv.ToString(), Encoding.UTF8);

            // Export aggregated JSON summary by (Mode, OutageSeconds) and by (VehicleFamily, Mode, OutageSeconds)
            var byModeAndDuration = modes.SelectMany(m => OutageDurationsS.Select(dur =>
            {
                var grp = rows.Where(r => r.ModeCode == m.Item1 && r.OutageSeconds == dur).ToArray();
                return AggregateGroup(m.Item1, "ALL", dur, grp);
            })).ToArray();

            var byVehicleModeDuration = VehicleFamilies.SelectMany(vf => modes.SelectMany(m => OutageDurationsS.Select(dur =>
            {
                var grp = rows.Where(r => r.VehicleFamily == vf && r.ModeCode == m.Item1 && r.OutageSeconds == dur).ToArray();
                return AggregateGroup(m.Item1, vf, dur, grp);
            }))).ToArray();

            var summary = new
            {
                schemaVersion = "hydronom.p13_localization_outage_campaign.v1",
                generatedUtc = DateTime.UtcNow.ToString("O"),
                outageDurationsSeconds = OutageDurationsS,
                pairedSeeds = PairedSeeds,
                vehicleFamilies = VehicleFamilies,
                totalRuns = rows.Count,
                byModeAndDuration,
                byVehicleModeDuration
            };

            File.WriteAllText(
                Path.Combine(outDir, "P13_LOCALIZATION_OUTAGE_SUMMARY.json"),
                JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }),
                Encoding.UTF8);
        }
    }

    private static object AggregateGroup(string mode, string family, int dur, LocalizationRunRow[] grp)
    {
        static double? Avg(IEnumerable<double?> vals)
        {
            var valid = vals.Where(v => v.HasValue).Select(v => v!.Value).ToArray();
            return valid.Length > 0 ? Math.Round(valid.Average(), 4) : null;
        }

        return new
        {
            vehicleFamily = family,
            mode,
            outageSeconds = dur,
            runCount = grp.Length,
            meanPositionRmseM = Avg(grp.Select(x => x.PositionRmseM)),
            meanMaxPositionErrorM = Avg(grp.Select(x => x.MaxPositionErrorM)),
            meanHeadingErrorDeg = Avg(grp.Select(x => x.HeadingErrorDeg)),
            meanVelocityErrorMps = Avg(grp.Select(x => x.VelocityErrorMps)),
            meanDriftRateMps = Avg(grp.Select(x => x.DriftRateMps)),
            meanReacquisitionTimeS = Avg(grp.Select(x => x.ReacquisitionTimeS)),
            meanEstimateAvailability01 = Math.Round(grp.Average(x => x.EstimateAvailability01), 4),
            meanCovarianceConsistencyRate01 = Avg(grp.Select(x => x.CovarianceConsistencyRate01)),
            meanCpuTimeMs = Math.Round(grp.Average(x => x.CpuTimeMs), 4),
            meanMemoryAllocatedKb = Math.Round(grp.Average(x => x.MemoryAllocatedKb), 2),
            meanProcessingLatencyMs = Math.Round(grp.Average(x => x.ProcessingLatencyMs), 4),
            totalRejectedFaults = grp.Sum(x => x.RejectedFaultyMeasurements)
        };
    }

    private static LocalizationRunRow ExecuteOutageRun(
        ConfluenceReferenceWorld world,
        string family,
        string modeCode,
        RuntimeLocalizationMode modeEnum,
        int outageSeconds,
        int seed)
    {
        var proc = Process.GetCurrentProcess();
        var cpuBefore = proc.TotalProcessorTime;
        long allocBefore = GC.GetTotalAllocatedBytes(precise: false);
        var sw = Stopwatch.StartNew();

        const double dt = 0.5; // 2 Hz fusion cadence so 300s runs cleanly & fast
        const double warmupS = 4.0;
        const double recoveryS = 8.0;
        double totalS = warmupS + outageSeconds + recoveryS;
        int totalSteps = (int)Math.Round(totalS / dt);

        var (startPos, cruiseSpeed, isSubmerged, useWheelOdom, useBaroVo) = family switch
        {
            "DERUN" => (new Vec3(50.0, 6.0, -5.0), 1.4, true, false, false),
            "ARAZI" => (new Vec3(-600.0, -180.0, 6.0), 1.8, false, true, false),
            "DEMIRAG" => (new Vec3(0.0, 0.0, 45.0), 6.0, false, false, true),
            _ => (new Vec3(50.0, 6.0, -0.3), 2.2, true, false, false) // MAVERA river USV with hull-mounted DVL
        };

        var rng = new DeterministicNoiseSource(seed + family.Length * 31 + outageSeconds * 7);
        var voAdapter = useBaroVo ? new SyntheticVoAdapter(seed + 505) : null;
        var runner = StateEstimatorRunner.CreateForLocalizationMode(modeEnum, visualOdometry: voAdapter);

        var imu = new PhysicalImuSensorModel(new SensorPhysicsParameters
        {
            SensorId = $"imu_{family}", VehicleId = $"{family.ToLowerInvariant()}-01", CoordinateFrame = "base_link",
            RateHz = 2.0, InitialBias = 0.055, DriftRatePerSec = 0.002, DropoutProbability = 0.0
        }, seed: seed + 11);

        var dvl = new UnderwaterDvlSensorModel(new SensorPhysicsParameters
        {
            SensorId = $"dvl_{family}", VehicleId = $"{family.ToLowerInvariant()}-01", CoordinateFrame = "base_link",
            RateHz = 2.0, NoiseStd = 0.04, DropoutProbability = 0.0
        }, seed: seed + 22);

        var wheel = new WheelOdometrySensorModel(new SensorPhysicsParameters
        {
            SensorId = $"wheel_{family}", VehicleId = $"{family.ToLowerInvariant()}-01", CoordinateFrame = "base_link",
            RateHz = 2.0, NoiseStd = 0.04, DropoutProbability = 0.0
        }, wheelRadiusM: 0.22, ticksPerRevolution: 1024, baseSlipRatio: 0.02, seed: seed + 33);

        string vehicleId = $"{family.ToLowerInvariant()}-01";
        double sumSqPos = 0.0, maxPosErr = 0.0, sumHeadErr = 0.0, sumVelErr = 0.0;
        double finalOutageErr = 0.0;
        int outageTicks = 0, outageValidTicks = 0, neesConsistentTicks = 0, neesTotalTicks = 0;
        double? reacquisitionTimeS = null;

        // Fault injection window: 2-second transient sensor anomaly halfway through the outage!
        double faultMidS = warmupS + outageSeconds * 0.5;

        for (int k = 0; k <= totalSteps; k++)
        {
            double t = k * dt;
            var ts = BaseUtc.AddSeconds(t);
            bool inOutage = t >= warmupS && t < warmupS + outageSeconds;
            bool inRecovery = t >= warmupS + outageSeconds;
            bool transientFault = inOutage && Math.Abs(t - faultMidS) <= 1.0;

            var trueVel = new Vec3(cruiseSpeed, 0.0, 0.0);
            var truePos = new Vec3(startPos.X + cruiseSpeed * t, startPos.Y, startPos.Z);
            const double trueYawDeg = 0.0;

            var samples = new List<SensorSample>(4);

            // 1. IMU always active
            var imuOut = imu.Sample(new Vec3(0, 0, 9.80665), Vec3.Zero, 0, 0, trueYawDeg, 18.0, ts, t, dt);
            if (imu.ToCoreSensorSample(imuOut, ts) is { } imCore) samples.Add(imCore);

            // 2. GNSS only during warmup & recovery (strictly absent during outage!)
            if (!inOutage)
            {
                var gpsPos = new Vec3(
                    truePos.X + rng.NextGaussian(0.0, 0.65),
                    truePos.Y + rng.NextGaussian(0.0, 0.65),
                    truePos.Z + rng.NextGaussian(0.0, 0.9));
                var gpsData = new GpsSampleData(null, null, gpsPos.Z, gpsPos.X, gpsPos.Y, gpsPos.Z,
                    cruiseSpeed + rng.NextGaussian(0.0, 0.15), 0.0, 1.0, 3, 12);
                var gId = SensorIdentity.Create($"gnss_{family}", "p13_campaign_gnss", SensorDataKind.Gps, "map", "GNSS");
                var gQual = SensorQuality.Good(SensorBackendKind.Sim, "p13_campaign_gnss", true, 0.95);
                samples.Add(SensorSample.Create(gId, SensorSourceInfo.Sim("p13_campaign_gnss"), k + 1, SensorDataKind.Gps, gpsData, gQual, SensorTiming.FromCapture(ts, ts, ts, 2.0, 2.0)));
            }

            // 3. Platform-appropriate aiding sensors
            if (isSubmerged)
            {
                var dvlOut = dvl.Sample(world, truePos, trueVel, 0, 0, trueYawDeg, ts, t, dt);
                if (transientFault && dvlOut.Valid)
                {
                    // Transient acoustic fish-school / aeration velocity spike (+7.5 m/s)
                    dvlOut = dvlOut with { MeasuredBodyVelocityMps = new Vec3(dvlOut.MeasuredBodyVelocityMps.X + 7.5, 0, 0) };
                }
                if (dvl.ToCoreSensorSample(dvlOut, ts) is { } dvlCore) samples.Add(dvlCore);

                double depthMeas = Math.Max(0.0, -truePos.Z + rng.NextGaussian(0.0, 0.08));
                samples.Add(CreateVerticalSample($"depth_{family}", depthMeas, null, ts, k + 1));
            }
            else if (useWheelOdom)
            {
                var odomOut = wheel.Sample(world, truePos, trueVel, trueYawDeg, ts, t, dt,
                    new WheelOdometryFaultOptions(WheelSpinPatinaj: transientFault));
                if (wheel.ToCoreSensorSample(odomOut, ts) is { } whCore) samples.Add(whCore);
                samples.Add(CreateVerticalSample($"baro_{family}", 0.0, truePos.Z + rng.NextGaussian(0.0, 0.12), ts, k + 1));
            }
            else if (useBaroVo)
            {
                samples.Add(CreateVerticalSample($"baro_{family}", 0.0, truePos.Z + rng.NextGaussian(0.0, 0.15), ts, k + 1));
                voAdapter!.PublishStep(ts, dt, trueVel, transientOutlier: transientFault);
            }

            var ctx = new FusionContext(vehicleId, ts, "map", 1500.0, $"loc-{family}-{modeCode}-{outageSeconds}-{seed}-{k}");
            var cand = runner.Run(samples, ctx);

            if (inOutage)
            {
                outageTicks++;
                if (cand.HasValue)
                {
                    outageValidTicks++;
                    var p = cand.Value.Pose;
                    var tw = cand.Value.Twist;
                    double pErr = Math.Sqrt(Math.Pow(p.X - truePos.X, 2) + Math.Pow(p.Y - truePos.Y, 2) + Math.Pow(p.Z - truePos.Z, 2));
                    double vErr = Math.Sqrt(Math.Pow(tw.Vx - trueVel.X, 2) + Math.Pow(tw.Vy - trueVel.Y, 2) + Math.Pow(tw.Vz - trueVel.Z, 2));
                    double hErr = Math.Abs(NormalizeDeg(p.YawDeg - trueYawDeg));

                    sumSqPos += pErr * pErr;
                    if (pErr > maxPosErr) maxPosErr = pErr;
                    sumHeadErr += hErr;
                    sumVelErr += vErr;
                    finalOutageErr = pErr;

                    if (runner.Estimator is GnssDeniedErrorStateKalmanEstimator eskf)
                    {
                        double nees = eskf.ComputePositionNees(truePos);
                        neesTotalTicks++;
                        if (nees <= 7.815) neesConsistentTicks++; // chi^2(df=3, p=0.95)
                    }
                }
            }
            else if (inRecovery && reacquisitionTimeS is null && cand.HasValue)
            {
                double pErr = Math.Sqrt(Math.Pow(cand.Value.Pose.X - truePos.X, 2) + Math.Pow(cand.Value.Pose.Y - truePos.Y, 2));
                if (pErr < 3.0)
                    reacquisitionTimeS = Math.Max(0.0, t - (warmupS + outageSeconds));
            }
        }

        sw.Stop();
        var cpuAfter = proc.TotalProcessorTime;
        long allocAfter = GC.GetTotalAllocatedBytes(precise: false);

        double avail = (double)outageValidTicks / Math.Max(1, outageTicks);
        double? posRmse = outageValidTicks > 0 ? Math.Sqrt(sumSqPos / outageValidTicks) : null;
        double? maxErr = outageValidTicks > 0 ? maxPosErr : null;
        double? headErr = outageValidTicks > 0 ? sumHeadErr / outageValidTicks : null;
        double? velErr = outageValidTicks > 0 ? sumVelErr / outageValidTicks : null;
        double? driftRate = outageValidTicks > 0 ? finalOutageErr / outageSeconds : null;
        double? covConsist = neesTotalTicks > 0 ? (double)neesConsistentTicks / neesTotalTicks : null;
        long rejected = runner.Estimator is GnssDeniedErrorStateKalmanEstimator e ? e.RejectedMeasurementCount : 0;

        return new LocalizationRunRow(
            VehicleFamily: family,
            ModeCode: modeCode,
            OutageSeconds: outageSeconds,
            Seed: seed,
            PositionRmseM: posRmse,
            MaxPositionErrorM: maxErr,
            HeadingErrorDeg: headErr,
            VelocityErrorMps: velErr,
            DriftRateMps: driftRate,
            ReacquisitionTimeS: reacquisitionTimeS,
            EstimateAvailability01: avail,
            CovarianceConsistencyRate01: covConsist,
            CpuTimeMs: Math.Max(0.0, (cpuAfter - cpuBefore).TotalMilliseconds),
            MemoryAllocatedKb: Math.Max(0.0, (allocAfter - allocBefore) / 1024.0),
            ProcessingLatencyMs: sw.Elapsed.TotalMilliseconds,
            RejectedFaultyMeasurements: rejected);
    }

    private static SensorSample CreateVerticalSample(string sensorId, double depthM, double? altM, DateTime ts, long seq)
    {
        var data = new DepthSampleData(depthM, 101.3 + depthM * 9.8, altM, 15.0, true);
        var id = SensorIdentity.Create(sensorId, "p13_vert", SensorDataKind.Depth, "base_link", "Depth/Baro");
        var qual = SensorQuality.Good(SensorBackendKind.Sim, "p13_vert", true, 0.94);
        return SensorSample.Create(id, SensorSourceInfo.Sim("p13_vert"), seq, SensorDataKind.Depth, data, qual, SensorTiming.FromCapture(ts, ts, ts, 2.0, 2.0));
    }

    private static double NormalizeDeg(double d)
    {
        while (d > 180.0) d -= 360.0;
        while (d < -180.0) d += 360.0;
        return d;
    }

    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate Hydronom.sln");
    }

    private sealed class SyntheticVoAdapter : IVisualOdometryAdapter
    {
        private readonly DeterministicNoiseSource _rng;
        private VisualOdometryDelta? _pending;

        public SyntheticVoAdapter(int seed) => _rng = new DeterministicNoiseSource(seed);
        public string AdapterName => "p13_synthetic_vo";
        public bool IsReady => _pending is not null;

        public void PublishStep(DateTime tsUtc, double dt, Vec3 trueVelBody, bool transientOutlier)
        {
            double outlierBoost = transientOutlier ? 9.0 : 0.0;
            var delta = new Vec3(
                (trueVelBody.X + outlierBoost + _rng.NextGaussian(0.0, 0.08)) * dt,
                (trueVelBody.Y + _rng.NextGaussian(0.0, 0.08)) * dt,
                (trueVelBody.Z + _rng.NextGaussian(0.0, 0.06)) * dt);
            _pending = new VisualOdometryDelta("vo_cam", tsUtc.AddSeconds(-dt), tsUtc, delta, 0.0, 0.08 * dt, 0.004, 72, true);
        }

        public bool TryConsumeLatestDelta(DateTime currentUtc, out VisualOdometryDelta? delta)
        {
            delta = _pending;
            _pending = null;
            return delta is not null;
        }
    }
}
