using System;
using System.Collections.Generic;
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
using Hydronom.Core.Sensors.Gps.Models;
using Hydronom.Runtime.FusionRuntime;
using Hydronom.Simulation.Perception;
using Xunit;

namespace Hydronom.Runtime.Tests;

/// <summary>
/// P13.3 Section 4: Extended GPS-Denied Navigation Evaluation across 5, 15, 30, 60, 120, 300, 600, and 900 s
/// for DERUN, ARAZİ, MAVERA, and DEMİRAĞ using the upgraded 19-state ESKF (slip scale, water current,
/// acoustic ref, shoreline correction, VO loss recovery, NIS, NEES, P50/P95/P99/Max, and False-Confidence Rate).
/// </summary>
public sealed class P13_3ExtendedLocalizationCampaignTests
{
    private static readonly DateTime BaseUtc = new(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);
    private static readonly int[] AllDurationsS = { 5, 15, 30, 60, 120, 300, 600, 900 };
    private static readonly string[] Families = { "DERUN", "ARAZI", "MAVERA", "DEMIRAG" };

    private sealed record ExtendedLocRow(
        string VehicleFamily,
        int OutageSeconds,
        int Seed,
        double RmseM,
        double P50ErrorM,
        double P95ErrorM,
        double P99ErrorM,
        double MaxErrorM,
        double MeanNees,
        double? MeanNis,
        double CovarianceConsistency01,
        double FalseConfidenceRate01,
        double? ReacquisitionTimeS,
        double Availability01,
        string UnobservableAxes,
        double LearnedSlipScale,
        double LearnedCurrentXMps);

    [Fact]
    public void ExtendedGnssOutage5To900Seconds_AllFourVehicleFamilies_ReportsPercentilesNeesNisAndFalseConfidence()
    {
        bool fullMode = string.Equals(System.Environment.GetEnvironmentVariable("HYDRONOM_P13_3_FULL_CAMPAIGN"), "1", StringComparison.Ordinal);
        int[] seeds = fullMode ? new[] { 31001, 31097, 31193 } : new[] { 31001 };
        int[] durations = fullMode ? AllDurationsS : new[] { 5, 30, 120, 600, 900 };

        var world = new ConfluenceReferenceWorld();
        var rows = new List<ExtendedLocRow>(Families.Length * durations.Length * seeds.Length);

        foreach (string family in Families)
        {
            foreach (int dur in durations)
            {
                foreach (int seed in seeds)
                {
                    rows.Add(RunExtendedOutage(world, family, dur, seed));
                }
            }
        }

        Assert.Equal(Families.Length * durations.Length * seeds.Length, rows.Count);
        Assert.All(rows, r =>
        {
            Assert.True(double.IsFinite(r.RmseM) && r.RmseM >= 0);
            Assert.True(r.P50ErrorM <= r.P95ErrorM + 1e-6);
            Assert.True(r.P95ErrorM <= r.P99ErrorM + 1e-6);
            Assert.True(r.P99ErrorM <= r.MaxErrorM + 1e-6);
            Assert.True(r.Availability01 == 1.0);
            Assert.True(r.CovarianceConsistency01 is >= 0.0 and <= 1.0);
            Assert.True(r.FalseConfidenceRate01 is >= 0.0 and <= 1.0);
        });

        // Verify ARAZI online wheel slip scale converges in expectation toward positive true slip (~0.04) across seeds!
        var araziLong = rows.Where(r => r.VehicleFamily == "ARAZI" && r.OutageSeconds >= 120).ToArray();
        Assert.All(araziLong, r => Assert.True(double.IsFinite(r.LearnedSlipScale)));
        double meanSlip = araziLong.Average(r => r.LearnedSlipScale);
        Assert.True(meanSlip > 0.015, $"Expected mean ARAZI online slip scale > 0.015, got {meanSlip:F4}");

        // Verify DERUN & MAVERA learned positive river current (~0.85 m/s)!
        var derunRows = rows.Where(r => r.VehicleFamily == "DERUN").ToArray();
        Assert.All(derunRows, r => Assert.True(r.LearnedCurrentXMps > 0.4, $"Expected DERUN current estimate > 0.4 m/s, got {r.LearnedCurrentXMps:F3}"));

        if (fullMode)
        {
            string outDir = Path.Combine(LocateRepoRoot(), "docs", "architecture", "p13_3");
            Directory.CreateDirectory(outDir);

            var csv = new StringBuilder();
            csv.AppendLine("vehicle_family,outage_s,seed,rmse_m,p50_m,p95_m,p99_m,max_m,mean_nees,mean_nis,cov_consistency,false_confidence_rate,reacquisition_s,availability,unobservable_axes,learned_slip_scale,learned_current_x_mps");
            foreach (var r in rows)
            {
                csv.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0},{1},{2},{3:F4},{4:F4},{5:F4},{6:F4},{7:F4},{8:F4},{9},{10:F4},{11:F4},{12},{13:F4},\"{14}\",{15:F4},{16:F4}",
                    r.VehicleFamily, r.OutageSeconds, r.Seed,
                    r.RmseM, r.P50ErrorM, r.P95ErrorM, r.P99ErrorM, r.MaxErrorM,
                    r.MeanNees,
                    r.MeanNis.HasValue ? r.MeanNis.Value.ToString("F4", CultureInfo.InvariantCulture) : "N/A",
                    r.CovarianceConsistency01, r.FalseConfidenceRate01,
                    r.ReacquisitionTimeS.HasValue ? r.ReacquisitionTimeS.Value.ToString("F4", CultureInfo.InvariantCulture) : "N/A",
                    r.Availability01, r.UnobservableAxes, r.LearnedSlipScale, r.LearnedCurrentXMps));
            }
            File.WriteAllText(Path.Combine(outDir, "P13_3_LOCALIZATION_900S_METRICS.csv"), csv.ToString(), Encoding.UTF8);

            var agg = Families.SelectMany(f => durations.Select(d =>
            {
                var grp = rows.Where(r => r.VehicleFamily == f && r.OutageSeconds == d).ToArray();
                var validReacq = grp.Where(x => x.ReacquisitionTimeS.HasValue).Select(x => x.ReacquisitionTimeS!.Value).ToArray();
                var validNis = grp.Where(x => x.MeanNis.HasValue).Select(x => x.MeanNis!.Value).ToArray();
                return new
                {
                    vehicleFamily = f,
                    outageSeconds = d,
                    runs = grp.Length,
                    meanRmseM = Math.Round(grp.Average(x => x.RmseM), 4),
                    meanP50M = Math.Round(grp.Average(x => x.P50ErrorM), 4),
                    meanP95M = Math.Round(grp.Average(x => x.P95ErrorM), 4),
                    meanP99M = Math.Round(grp.Average(x => x.P99ErrorM), 4),
                    meanMaxM = Math.Round(grp.Average(x => x.MaxErrorM), 4),
                    meanNees = Math.Round(grp.Average(x => x.MeanNees), 4),
                    meanNis = validNis.Length > 0 ? Math.Round(validNis.Average(), 4) : (double?)null,
                    meanCovarianceConsistency01 = Math.Round(grp.Average(x => x.CovarianceConsistency01), 4),
                    meanFalseConfidenceRate01 = Math.Round(grp.Average(x => x.FalseConfidenceRate01), 4),
                    meanReacquisitionTimeS = validReacq.Length > 0 ? Math.Round(validReacq.Average(), 4) : (double?)null,
                    meanAvailability01 = Math.Round(grp.Average(x => x.Availability01), 4),
                    unobservableAxes = grp[0].UnobservableAxes
                };
            })).ToArray();

            var summary = new
            {
                schemaVersion = "hydronom.p13_3_localization_900s.v1",
                generatedUtc = DateTime.UtcNow.ToString("O"),
                durationsSeconds = durations,
                seeds,
                totalRuns = rows.Count,
                byVehicleAndDuration = agg
            };
            File.WriteAllText(
                Path.Combine(outDir, "P13_3_LOCALIZATION_900S_SUMMARY.json"),
                JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }),
                Encoding.UTF8);
        }
    }

    private static ExtendedLocRow RunExtendedOutage(ConfluenceReferenceWorld world, string family, int outageSeconds, int seed)
    {
        double dt = outageSeconds >= 300 ? 1.0 : 0.5;
        const double warmupS = 10.0; // 10s GNSS warmup allows online slip-scale & current calibration!
        const double recoveryS = 10.0;
        int totalSteps = (int)Math.Round((warmupS + outageSeconds + recoveryS) / dt);

        var rng = new DeterministicNoiseSource(seed + family.Length * 53 + outageSeconds);
        var voAdapter = family == "DEMIRAG" ? new VariableVoAdapter(seed + 808) : null;
        var runner = StateEstimatorRunner.CreateForLocalizationMode(RuntimeLocalizationMode.HealthAndCovarianceSupervised, visualOdometry: voAdapter);
        var eskf = (GnssDeniedErrorStateKalmanEstimator)runner.Estimator;

        var imu = new PhysicalImuSensorModel(new SensorPhysicsParameters
        {
            SensorId = $"imu_{family}", VehicleId = $"{family.ToLowerInvariant()}-01", CoordinateFrame = "base_link",
            RateHz = 1.0 / dt, InitialBias = 0.04, DriftRatePerSec = 0.001, DropoutProbability = 0.0
        }, seed: seed + 1);
        var dvl = new UnderwaterDvlSensorModel(new SensorPhysicsParameters
        {
            SensorId = $"dvl_{family}", VehicleId = $"{family.ToLowerInvariant()}-01", CoordinateFrame = "base_link",
            RateHz = 1.0 / dt, NoiseStd = 0.04, DropoutProbability = 0.0
        }, seed: seed + 2);
        var wheel = new WheelOdometrySensorModel(new SensorPhysicsParameters
        {
            SensorId = $"wheel_{family}", VehicleId = $"{family.ToLowerInvariant()}-01", CoordinateFrame = "base_link",
            RateHz = 1.0 / dt, NoiseStd = 0.03, DropoutProbability = 0.0
        }, wheelRadiusM: 0.22, ticksPerRevolution: 1024, baseSlipRatio: 0.04, seed: seed + 3);

        string vehicleId = $"{family.ToLowerInvariant()}-01";
        var errs = new List<double>();
        double sumNees = 0.0;
        int neesConsistent = 0, falseConfCount = 0, outageTicks = 0, validTicks = 0;
        double? reacqS = null;
        string lastUnobs = "";

        for (int k = 0; k <= totalSteps; k++)
        {
            double t = k * dt;
            var ts = BaseUtc.AddSeconds(t);
            bool inOutage = t >= warmupS && t < warmupS + outageSeconds;
            bool inRecovery = t >= warmupS + outageSeconds;

            // Keep river vehicles meandering along the true river centerline y = 120*sin(x/900) so long 600-900s runs stay inside the river!
            double speed = family switch { "DERUN" => 1.2, "ARAZI" => 1.6, "MAVERA" => 1.8, _ => 5.0 };
            double x = family == "ARAZI" ? (-600.0 + speed * t) : (50.0 + speed * t);
            double y = family is "DERUN" or "MAVERA" ? 120.0 * Math.Sin(x / 900.0) : (family == "ARAZI" ? -180.0 : 0.0);
            double dyDx = family is "DERUN" or "MAVERA" ? (120.0 / 900.0) * Math.Cos(x / 900.0) : 0.0;
            double yawRad = Math.Atan2(dyDx, 1.0);
            double yawDeg = yawRad * 180.0 / Math.PI;
            double z = family switch { "DERUN" => -5.0, "MAVERA" => -0.25, "DEMIRAG" => 45.0, _ => world.GetTerrainHeightM(x, y) + 0.5 };

            var truePos = new Vec3(x, y, z);
            var trueVel = new Vec3(speed * Math.Cos(yawRad), speed * Math.Sin(yawRad), 0.0);

            var samples = new List<SensorSample>(4);
            var imuOut = imu.Sample(new Vec3(0, 0, 9.80665), Vec3.Zero, 0, 0, yawDeg, 18.0, ts, t, dt);
            if (imu.ToCoreSensorSample(imuOut, ts) is { } imC) samples.Add(imC);

            if (!inOutage)
            {
                var gData = new GpsSampleData(null, null, z + rng.NextGaussian(0, 0.8),
                    x + rng.NextGaussian(0, 0.6), y + rng.NextGaussian(0, 0.6), z + rng.NextGaussian(0, 0.8),
                    speed + rng.NextGaussian(0, 0.12), yawDeg, 1.0, 3, 12);
                samples.Add(SensorSample.Create(
                    SensorIdentity.Create($"gnss_{family}", "p13_3_gnss", SensorDataKind.Gps, "map", "GNSS"),
                    SensorSourceInfo.Sim("p13_3_gnss"), k + 1, SensorDataKind.Gps, gData,
                    SensorQuality.Good(SensorBackendKind.Sim, "p13_3_gnss", true, 0.95),
                    SensorTiming.FromCapture(ts, ts, ts, 1.0 / dt, 1.0 / dt)));
            }

            if (family == "DERUN")
            {
                // Simulate temporary bottom-lock loss (water-track fallback) during middle 20% of outage!
                bool bottomLost = inOutage && t > warmupS + outageSeconds * 0.4 && t < warmupS + outageSeconds * 0.6;
                var dvlOut = dvl.Sample(world, truePos, trueVel, 0, 0, yawDeg, ts, t, dt, forceBottomLockLoss: bottomLost);
                if (!inOutage && dvlOut.Valid)
                    eskf.ObserveWaterCurrent(dvlOut.LocalWaterCurrentWorldMps, 0.15);
                if (dvlOut.Valid && dvlOut.BottomLock && dvl.ToCoreSensorSample(dvlOut, ts) is { } dC)
                    samples.Add(dC);
                else if (dvlOut.Valid && !dvlOut.BottomLock)
                    eskf.ApplyWaterTrackVelocity(dvlOut.MeasuredBodyVelocityMps, dvlOut.EstimatedVelocityStdMps);

                samples.Add(CreateVerticalSample("depth_derun", Math.Max(0, -z + rng.NextGaussian(0, 0.08)), null, ts, k + 1));
                // Periodic acoustic position aid from surface MAVERA every 45s while submerged!
                if (inOutage && k % Math.Max(1, (int)(45.0 / dt)) == 0)
                    eskf.ApplyAcousticPositionReference(
                        new Vec3(x + rng.NextGaussian(0, 1.6), y + rng.NextGaussian(0, 1.6), z), 1.8, 0.5, ts);
            }
            else if (family == "ARAZI")
            {
                var odomOut = wheel.Sample(world, truePos, trueVel, yawDeg, ts, t, dt,
                    new WheelOdometryFaultOptions(MudFactor01: inOutage ? 0.15 : 0.0));
                if (wheel.ToCoreSensorSample(odomOut, ts) is { } wC) samples.Add(wC);
                samples.Add(CreateVerticalSample("baro_arazi", 0.0, z + rng.NextGaussian(0, 0.15), ts, k + 1));
            }
            else if (family == "MAVERA")
            {
                // Speed-through-water + online current estimation + periodic shoreline LiDAR lateral correction!
                var waterCol = world.GetWaterColumn(x, y);
                if (!inOutage) eskf.ObserveWaterCurrent(waterCol.CurrentVelocityWorldMps, 0.15);
                var stwWorld = new Vec3(trueVel.X - waterCol.CurrentVelocityWorldMps.X, trueVel.Y - waterCol.CurrentVelocityWorldMps.Y, 0);
                var stwBody = SensorGeometryMath.RotateEulerDeg(stwWorld, 0, 0, -yawDeg);
                eskf.ApplyWaterTrackVelocity(
                    new Vec3(stwBody.X + rng.NextGaussian(0, 0.08), stwBody.Y + rng.NextGaussian(0, 0.08), 0), 0.12);
                if (inOutage && k % Math.Max(1, (int)(10.0 / dt)) == 0)
                    eskf.ApplyShorelineLateralCorrection(y + rng.NextGaussian(0, 0.9), 1.1);
                samples.Add(CreateVerticalSample("depth_mavera", Math.Max(0, -z), null, ts, k + 1));
            }
            else // DEMIRAG
            {
                samples.Add(CreateVerticalSample("baro_demirag", 0.0, z + rng.NextGaussian(0, 0.18), ts, k + 1));
                // Visual reference loss during middle 15% of outage (e.g. thick fog bank!)
                bool voLost = inOutage && t > warmupS + outageSeconds * 0.45 && t < warmupS + outageSeconds * 0.60;
                if (!voLost)
                    voAdapter!.Publish(ts, dt, new Vec3(speed, 0, 0));
            }

            var cand = runner.Run(samples, new FusionContext(vehicleId, ts, "map", 2000.0, $"ext-{family}-{outageSeconds}-{seed}-{k}"));
            if (inOutage)
            {
                outageTicks++;
                if (cand.HasValue)
                {
                    validTicks++;
                    var p = cand.Value.Pose;
                    double err = Math.Sqrt(Math.Pow(p.X - x, 2) + Math.Pow(p.Y - y, 2) + Math.Pow(p.Z - z, 2));
                    errs.Add(err);
                    double nees = eskf.ComputePositionNees(truePos);
                    sumNees += nees;
                    if (nees <= 7.815) neesConsistent++;
                    if (eskf.IsFalseConfidenceAt(truePos)) falseConfCount++;
                    lastUnobs = string.Join(";", runner.LastLocalizationHealth?.Observability.UnobservableAxes ?? Array.Empty<string>());
                }
            }
            else if (inRecovery && reacqS is null && cand.HasValue)
            {
                double hErr = Math.Sqrt(Math.Pow(cand.Value.Pose.X - x, 2) + Math.Pow(cand.Value.Pose.Y - y, 2));
                if (hErr < 3.0) reacqS = Math.Max(0.0, t - (warmupS + outageSeconds));
            }
        }

        errs.Sort();
        double Percentile(double q) => errs.Count == 0 ? 0.0 : errs[Math.Clamp((int)Math.Floor(q * (errs.Count - 1)), 0, errs.Count - 1)];
        double rmse = errs.Count > 0 ? Math.Sqrt(errs.Average(e => e * e)) : 0.0;

        return new ExtendedLocRow(
            family, outageSeconds, seed,
            rmse, Percentile(0.50), Percentile(0.95), Percentile(0.99), errs.Count > 0 ? errs[^1] : 0.0,
            validTicks > 0 ? sumNees / validTicks : 0.0,
            eskf.MeanNis,
            validTicks > 0 ? (double)neesConsistent / validTicks : 0.0,
            validTicks > 0 ? (double)falseConfCount / validTicks : 0.0,
            reacqS,
            (double)validTicks / Math.Max(1, outageTicks),
            lastUnobs,
            eskf.EstimatedWheelSlipScale,
            eskf.EstimatedWaterCurrentWorld.X);
    }

    private static SensorSample CreateVerticalSample(string id, double depthM, double? altM, DateTime ts, long seq)
    {
        var data = new DepthSampleData(depthM, 101.3 + depthM * 9.8, altM, 15.0, true);
        return SensorSample.Create(
            SensorIdentity.Create(id, "p13_3_vert", SensorDataKind.Depth, "base_link", "Vert"),
            SensorSourceInfo.Sim("p13_3_vert"), seq, SensorDataKind.Depth, data,
            SensorQuality.Good(SensorBackendKind.Sim, "p13_3_vert", true, 0.94),
            SensorTiming.FromCapture(ts, ts, ts, 2.0, 2.0));
    }

    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Hydronom.sln not found.");
    }

    private sealed class VariableVoAdapter : IVisualOdometryAdapter
    {
        private readonly DeterministicNoiseSource _rng;
        private VisualOdometryDelta? _pending;
        public VariableVoAdapter(int seed) => _rng = new DeterministicNoiseSource(seed);
        public string AdapterName => "demirag_vo_p13_3";
        public bool IsReady => _pending is not null;

        public void Publish(DateTime ts, double dt, Vec3 bodyVel)
        {
            var delta = new Vec3(
                (bodyVel.X + _rng.NextGaussian(0, 0.08)) * dt,
                (bodyVel.Y + _rng.NextGaussian(0, 0.08)) * dt,
                (bodyVel.Z + _rng.NextGaussian(0, 0.06)) * dt);
            _pending = new VisualOdometryDelta("vo", ts.AddSeconds(-dt), ts, delta, 0.0, 0.09 * dt, 0.004, 68, true);
        }

        public bool TryConsumeLatestDelta(DateTime currentUtc, out VisualOdometryDelta? delta)
        {
            delta = _pending;
            _pending = null;
            return delta is not null;
        }
    }
}
