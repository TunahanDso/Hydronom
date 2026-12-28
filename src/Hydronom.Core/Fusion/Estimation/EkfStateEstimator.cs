using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Fusion.Diagnostics;
using Hydronom.Core.Fusion.Models;
using Hydronom.Core.Fusion.Quality;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Depth.Models;
using Hydronom.Core.Sensors.Gps.Models;
using Hydronom.Core.Sensors.Imu.Models;
using Hydronom.Core.State.Models;

namespace Hydronom.Core.Fusion.Estimation;

public sealed record EkfOptions(
    double ProcessNoisePosM2PerSec = 0.02,
    double ProcessNoiseVelMps2PerSec = 1.50,
    double ProcessNoiseAttRad2PerSec = 0.015,
    double GpsPositionNoiseStdM = 0.80,
    double GpsVelocityNoiseStdMps = 0.35,
    double DepthNoiseStdM = 0.12,
    double ImuAttitudeNoiseStdRad = 0.04,
    double GpsMahalanobisGate2D = 13.816,   // chi^2(df=2, p=0.999)
    double DepthMahalanobisGate1D = 10.828, // chi^2(df=1, p=0.999)
    double AttitudeMahalanobisGate1D = 10.828,
    double MinVarianceFloor = 1e-9)
{
    public void Validate()
    {
        if (!double.IsFinite(ProcessNoisePosM2PerSec) || ProcessNoisePosM2PerSec < 0.0) throw new ArgumentOutOfRangeException(nameof(ProcessNoisePosM2PerSec));
        if (!double.IsFinite(ProcessNoiseVelMps2PerSec) || ProcessNoiseVelMps2PerSec < 0.0) throw new ArgumentOutOfRangeException(nameof(ProcessNoiseVelMps2PerSec));
        if (!double.IsFinite(ProcessNoiseAttRad2PerSec) || ProcessNoiseAttRad2PerSec < 0.0) throw new ArgumentOutOfRangeException(nameof(ProcessNoiseAttRad2PerSec));
        if (!double.IsFinite(GpsPositionNoiseStdM) || GpsPositionNoiseStdM <= 0.0) throw new ArgumentOutOfRangeException(nameof(GpsPositionNoiseStdM));
        if (!double.IsFinite(GpsVelocityNoiseStdMps) || GpsVelocityNoiseStdMps <= 0.0) throw new ArgumentOutOfRangeException(nameof(GpsVelocityNoiseStdMps));
        if (!double.IsFinite(DepthNoiseStdM) || DepthNoiseStdM <= 0.0) throw new ArgumentOutOfRangeException(nameof(DepthNoiseStdM));
        if (!double.IsFinite(ImuAttitudeNoiseStdRad) || ImuAttitudeNoiseStdRad <= 0.0) throw new ArgumentOutOfRangeException(nameof(ImuAttitudeNoiseStdRad));
        if (!double.IsFinite(GpsMahalanobisGate2D) || GpsMahalanobisGate2D <= 0.0) throw new ArgumentOutOfRangeException(nameof(GpsMahalanobisGate2D));
        if (!double.IsFinite(DepthMahalanobisGate1D) || DepthMahalanobisGate1D <= 0.0) throw new ArgumentOutOfRangeException(nameof(DepthMahalanobisGate1D));
        if (!double.IsFinite(AttitudeMahalanobisGate1D) || AttitudeMahalanobisGate1D <= 0.0) throw new ArgumentOutOfRangeException(nameof(AttitudeMahalanobisGate1D));
        if (!double.IsFinite(MinVarianceFloor) || MinVarianceFloor <= 0.0) throw new ArgumentOutOfRangeException(nameof(MinVarianceFloor));
    }
}

public readonly record struct EkfMeasurementUpdateResult(
    bool Accepted,
    double MahalanobisDistanceSq,
    string Reason);

/// <summary>
/// Classical 9-state Extended Kalman Filter (EKF) state estimator with Joseph-form PSD covariance
/// propagation and Mahalanobis chi-squared outlier gating over [px, py, pz, vx, vy, vz, roll, pitch, yaw]
/// (HYD-F05-02).
/// </summary>
public sealed class EkfStateEstimator : StateEstimator
{
    private const int N = StateCovariance.Dimension;
    private const double DegToRad = Math.PI / 180.0;
    private const double RadToDeg = 180.0 / Math.PI;

    private readonly EkfOptions _options;
    private readonly double[] _x = new double[N];
    private double[,] _p;
    private bool _initialized;
    private DateTime _lastTimestampUtc;
    private FusedState? _lastFusedState;
    private Vec3 _lastAngularVelocityDegSec;

    public EkfStateEstimator(EkfOptions? options = null, StateCovariance? initialCovariance = null)
        : base("ekf_state_estimator")
    {
        _options = options ?? new EkfOptions();
        _options.Validate();

        _p = (initialCovariance ?? StateCovariance.Diagonal(
            25.0, 25.0, 4.0,
            9.0, 9.0, 2.0,
            0.5, 0.5, 1.0)).ToMatrix();
    }

    public bool IsInitialized => _initialized;
    public long RejectedOutlierCount { get; private set; }
    public double LastMahalanobisDistanceSq { get; private set; }
    public StateCovariance CurrentCovariance => StateCovariance.FromMatrix(_p, enforceSymmetry: true);

    public Vec3 EstimatedPositionM => new(_x[0], _x[1], _x[2]);
    public Vec3 EstimatedVelocityMps => new(_x[3], _x[4], _x[5]);
    public Vec3 EstimatedAttitudeRad => new(_x[6], _x[7], _x[8]);

    public void InitializeState(
        Vec3 positionM,
        Vec3 velocityMps,
        Vec3 attitudeRad,
        DateTime timestampUtc,
        StateCovariance? covariance = null)
    {
        if (timestampUtc == default || timestampUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("timestampUtc must be valid UTC.", nameof(timestampUtc));

        _x[0] = positionM.X; _x[1] = positionM.Y; _x[2] = positionM.Z;
        _x[3] = velocityMps.X; _x[4] = velocityMps.Y; _x[5] = velocityMps.Z;
        _x[6] = WrapAngleRad(attitudeRad.X);
        _x[7] = WrapAngleRad(attitudeRad.Y);
        _x[8] = WrapAngleRad(attitudeRad.Z);

        if (covariance is not null)
            _p = covariance.ToMatrix();

        _lastTimestampUtc = timestampUtc;
        _initialized = true;
    }

    /// <summary>
    /// Nonlinear EKF time-update step propagating state and covariance P = F P F^T + Q(dt).
    /// </summary>
    public void Predict(double dtSeconds, Vec3? linearAccelWorldMps2 = null, Vec3? angularRateRadPerSec = null)
    {
        if (!double.IsFinite(dtSeconds) || dtSeconds < 0.0)
            throw new ArgumentOutOfRangeException(nameof(dtSeconds), "dtSeconds must be finite and non-negative.");
        if (dtSeconds == 0.0)
            return;

        var a = linearAccelWorldMps2 ?? Vec3.Zero;
        var w = angularRateRadPerSec ?? Vec3.Zero;

        // Constant-velocity + optional acceleration kinematics
        _x[0] += _x[3] * dtSeconds + 0.5 * a.X * dtSeconds * dtSeconds;
        _x[1] += _x[4] * dtSeconds + 0.5 * a.Y * dtSeconds * dtSeconds;
        _x[2] += _x[5] * dtSeconds + 0.5 * a.Z * dtSeconds * dtSeconds;
        _x[3] += a.X * dtSeconds;
        _x[4] += a.Y * dtSeconds;
        _x[5] += a.Z * dtSeconds;
        _x[6] = WrapAngleRad(_x[6] + w.X * dtSeconds);
        _x[7] = WrapAngleRad(_x[7] + w.Y * dtSeconds);
        _x[8] = WrapAngleRad(_x[8] + w.Z * dtSeconds);

        // Jacobian F = I + dt * d(x_dot)/dx
        var f = IdentityMatrix(N);
        f[0, 3] = dtSeconds;
        f[1, 4] = dtSeconds;
        f[2, 5] = dtSeconds;

        var fp = Multiply(f, _p);
        var fpft = MultiplyTransposeB(fp, f);

        // Process noise Q(dt) scaled linearly with dt
        double qp = _options.ProcessNoisePosM2PerSec * dtSeconds;
        double qv = _options.ProcessNoiseVelMps2PerSec * dtSeconds;
        double qa = _options.ProcessNoiseAttRad2PerSec * dtSeconds;

        fpft[0, 0] += qp; fpft[1, 1] += qp; fpft[2, 2] += qp;
        fpft[3, 3] += qv; fpft[4, 4] += qv; fpft[5, 5] += qv;
        fpft[6, 6] += qa; fpft[7, 7] += qa; fpft[8, 8] += qa;

        _p = Symmetrize(fpft);
    }

    /// <summary>
    /// 2D GPS horizontal position measurement update with exact 2D Mahalanobis chi-squared outlier gate
    /// and Joseph-form covariance update.
    /// </summary>
    public EkfMeasurementUpdateResult UpdateGpsHorizontalPosition(double measX, double measY, double? noiseStdM = null)
    {
        if (!double.IsFinite(measX) || !double.IsFinite(measY))
        {
            RejectedOutlierCount++;
            return new EkfMeasurementUpdateResult(false, double.PositiveInfinity, "GPS_NON_FINITE");
        }

        double std = noiseStdM ?? _options.GpsPositionNoiseStdM;
        double r = std * std;

        double y0 = measX - _x[0];
        double y1 = measY - _x[1];

        // Innovation covariance S = H P H^T + R (2x2 for states 0, 1)
        double s00 = _p[0, 0] + r;
        double s01 = _p[0, 1];
        double s10 = _p[1, 0];
        double s11 = _p[1, 1] + r;

        double det = s00 * s11 - s01 * s10;
        if (det <= 1e-18 || !double.IsFinite(det))
        {
            RejectedOutlierCount++;
            return new EkfMeasurementUpdateResult(false, double.PositiveInfinity, "GPS_SINGULAR_INNOVATION");
        }

        double inv00 = s11 / det;
        double inv01 = -s01 / det;
        double inv10 = -s10 / det;
        double inv11 = s00 / det;

        double mahaSq = y0 * (inv00 * y0 + inv01 * y1) + y1 * (inv10 * y0 + inv11 * y1);
        LastMahalanobisDistanceSq = mahaSq;

        if (!double.IsFinite(mahaSq) || mahaSq > _options.GpsMahalanobisGate2D)
        {
            RejectedOutlierCount++;
            return new EkfMeasurementUpdateResult(false, mahaSq, $"GPS_MAHALANOBIS_OUTLIER({mahaSq:F2}>{_options.GpsMahalanobisGate2D:F2})");
        }

        // Kalman gain K = P H^T S^-1 (9x2)
        var k = new double[N, 2];
        for (int i = 0; i < N; i++)
        {
            k[i, 0] = _p[i, 0] * inv00 + _p[i, 1] * inv10;
            k[i, 1] = _p[i, 0] * inv01 + _p[i, 1] * inv11;
            _x[i] += k[i, 0] * y0 + k[i, 1] * y1;
        }
        _x[6] = WrapAngleRad(_x[6]);
        _x[7] = WrapAngleRad(_x[7]);
        _x[8] = WrapAngleRad(_x[8]);

        // Joseph-form update: P = (I - K H) P (I - K H)^T + K R K^T
        var iMinusKh = IdentityMatrix(N);
        for (int i = 0; i < N; i++)
        {
            iMinusKh[i, 0] -= k[i, 0];
            iMinusKh[i, 1] -= k[i, 1];
        }

        var tmp = Multiply(iMinusKh, _p);
        var pNext = MultiplyTransposeB(tmp, iMinusKh);
        for (int i = 0; i < N; i++)
        {
            for (int j = 0; j < N; j++)
            {
                pNext[i, j] += (k[i, 0] * k[j, 0] + k[i, 1] * k[j, 1]) * r;
            }
        }

        _p = Symmetrize(pNext);
        return new EkfMeasurementUpdateResult(true, mahaSq, "GPS_ACCEPTED");
    }

    public EkfMeasurementUpdateResult UpdateDepth(double depthMeters, double? noiseStdM = null)
    {
        if (!double.IsFinite(depthMeters) || depthMeters < 0.0)
        {
            RejectedOutlierCount++;
            return new EkfMeasurementUpdateResult(false, double.PositiveInfinity, "DEPTH_INVALID");
        }
        // Hydronom world Z is +up, so z = -depth
        return UpdateScalarState(2, -depthMeters, noiseStdM ?? _options.DepthNoiseStdM, _options.DepthMahalanobisGate1D, isAngle: false, "DEPTH");
    }

    public EkfMeasurementUpdateResult UpdateImuAttitude(double rollRad, double pitchRad, double yawRad, double? noiseStdRad = null)
    {
        double std = noiseStdRad ?? _options.ImuAttitudeNoiseStdRad;
        var rRoll = UpdateScalarState(6, rollRad, std, _options.AttitudeMahalanobisGate1D, isAngle: true, "IMU_ROLL");
        var rPitch = UpdateScalarState(7, pitchRad, std, _options.AttitudeMahalanobisGate1D, isAngle: true, "IMU_PITCH");
        var rYaw = UpdateScalarState(8, yawRad, std, _options.AttitudeMahalanobisGate1D, isAngle: true, "IMU_YAW");

        bool anyAccepted = rRoll.Accepted || rPitch.Accepted || rYaw.Accepted;
        double maxMaha = Math.Max(rRoll.MahalanobisDistanceSq, Math.Max(rPitch.MahalanobisDistanceSq, rYaw.MahalanobisDistanceSq));
        return new EkfMeasurementUpdateResult(anyAccepted, maxMaha, anyAccepted ? "IMU_ATTITUDE_ACCEPTED" : "IMU_ATTITUDE_REJECTED");
    }

    public EkfMeasurementUpdateResult UpdateHorizontalVelocity(double vxMps, double vyMps, double? noiseStdMps = null)
    {
        double std = noiseStdMps ?? _options.GpsVelocityNoiseStdMps;
        var rx = UpdateScalarState(3, vxMps, std, _options.GpsMahalanobisGate2D, isAngle: false, "GPS_VX");
        var ry = UpdateScalarState(4, vyMps, std, _options.GpsMahalanobisGate2D, isAngle: false, "GPS_VY");
        return new EkfMeasurementUpdateResult(rx.Accepted && ry.Accepted, Math.Max(rx.MahalanobisDistanceSq, ry.MahalanobisDistanceSq),
            rx.Accepted && ry.Accepted ? "GPS_VEL_ACCEPTED" : "GPS_VEL_PARTIAL_OR_REJECTED");
    }

    public override FusedState? Fuse(IReadOnlyList<SensorSample> samples, FusionContext context)
    {
        ArgumentNullException.ThrowIfNull(samples);
        var selected = FusionSampleCohort.Select(samples, context, includeDepth: true);
        if (selected.Length == 0)
        {
            LastDiagnostics = FusionDiagnostics.Empty(Name) with { Summary = "NO_ELIGIBLE_SAMPLES" };
            return null;
        }

        var imuSample = selected.FirstOrDefault(s => s.DataKind == SensorDataKind.Imu);
        var gpsSample = selected.FirstOrDefault(s => s.DataKind == SensorDataKind.Gps);
        var depthSample = selected.FirstOrDefault(s => s.DataKind == SensorDataKind.Depth);

        DateTime nowUtc = selected.Max(s => s.TimestampUtc);
        if (!_initialized)
        {
            double x0 = gpsSample.Data is GpsSampleData g0 && g0.X.HasValue ? g0.X.Value : 0.0;
            double y0 = gpsSample.Data is GpsSampleData g1 && g1.Y.HasValue ? g1.Y.Value : 0.0;
            double z0 = depthSample.Data is DepthSampleData d0
                ? (d0.AltitudeMeters ?? -d0.DepthMeters)
                : (gpsSample.Data is GpsSampleData g2 ? (g2.Z ?? g2.AltitudeMeters ?? 0.0) : 0.0);
            double roll0 = imuSample.Data is ImuSampleData im0 && im0.RollDeg.HasValue ? im0.RollDeg.Value * DegToRad : 0.0;
            double pitch0 = imuSample.Data is ImuSampleData im1 && im1.PitchDeg.HasValue ? im1.PitchDeg.Value * DegToRad : 0.0;
            double yaw0 = imuSample.Data is ImuSampleData im2 && im2.YawDeg.HasValue ? im2.YawDeg.Value * DegToRad : 0.0;

            InitializeState(new Vec3(x0, y0, z0), Vec3.Zero, new Vec3(roll0, pitch0, yaw0), nowUtc);
        }
        else
        {
            double dt = Math.Max(0.0, (nowUtc - _lastTimestampUtc).TotalSeconds);
            Vec3? gyro = imuSample.Data is ImuSampleData im ? new Vec3(im.GxRadSec, im.GyRadSec, im.GzRadSec) : null;
            Predict(dt, null, gyro);
            _lastTimestampUtc = nowUtc;
        }

        var acceptedSamples = new List<SensorSample>(selected.Length);

        if (imuSample.Data is ImuSampleData imu)
        {
            double roll = imu.RollDeg.HasValue ? imu.RollDeg.Value * DegToRad : _x[6];
            double pitch = imu.PitchDeg.HasValue ? imu.PitchDeg.Value * DegToRad : _x[7];
            double yaw = imu.YawDeg.HasValue ? imu.YawDeg.Value * DegToRad : _x[8];
            var r = UpdateImuAttitude(roll, pitch, yaw);
            _lastAngularVelocityDegSec = new Vec3(imu.GxRadSec * RadToDeg, imu.GyRadSec * RadToDeg, imu.GzRadSec * RadToDeg);
            if (r.Accepted)
                acceptedSamples.Add(imuSample);
        }

        if (gpsSample.Data is GpsSampleData gps && gps.X.HasValue && gps.Y.HasValue)
        {
            double hdop = gps.Hdop ?? 1.0;
            double std = Math.Max(_options.GpsPositionNoiseStdM, hdop * 0.5);
            var r = UpdateGpsHorizontalPosition(gps.X.Value, gps.Y.Value, std);
            if (r.Accepted)
            {
                acceptedSamples.Add(gpsSample);
                if (gps.SpeedMps is { } spd && spd > 0.05 && gps.CourseDeg is { } course)
                {
                    double courseRad = course * DegToRad;
                    UpdateHorizontalVelocity(spd * Math.Cos(courseRad), spd * Math.Sin(courseRad));
                }
            }
        }

        if (depthSample.Data is DepthSampleData depth)
        {
            double effectiveDepthMeters = depth.AltitudeMeters.HasValue ? -depth.AltitudeMeters.Value : depth.DepthMeters;
            var r = UpdateDepth(effectiveDepthMeters);
            if (r.Accepted)
                acceptedSamples.Add(depthSample);
        }

        if (acceptedSamples.Count == 0)
        {
            LastDiagnostics = FusionDiagnostics.Empty(Name) with { Summary = "ALL_MEASUREMENTS_REJECTED_BY_MAHALANOBIS_GATE" };
            return null;
        }

        var cov = CurrentCovariance;
        var posStd = cov.PositionStdDevM;
        double confidence = Math.Clamp(1.0 / (1.0 + 0.15 * posStd.Length), 0.1, 0.99);
        var usedArr = acceptedSamples.ToArray();
        var rejectedIds = FusionSampleCohort.Rejected(samples, usedArr);

        var baseFused = FusionEstimateBuilder.Build(
            used: usedArr,
            context: context,
            previous: _lastFusedState,
            confidence: confidence,
            rejectedCount: rejectedIds.Length,
            summary: $"EKF(trace={cov.Trace:F3},rejected={RejectedOutlierCount})");

        double yawDeg = WrapAngleRad(_x[8]) * RadToDeg;
        var filtered = baseFused with
        {
            Pose = new VehiclePose(_x[0], _x[1], _x[2], yawDeg, context.FrameId),
            Twist = new VehicleTwist(_x[3], _x[4], _x[5], _lastAngularVelocityDegSec.Z),
            Attitude = new VehicleAttitude(
                _x[6] * RadToDeg,
                _x[7] * RadToDeg,
                yawDeg,
                _lastAngularVelocityDegSec.X,
                _lastAngularVelocityDegSec.Y,
                _lastAngularVelocityDegSec.Z)
        };

        _lastFusedState = filtered;
        LastDiagnostics = FusionDiagnostics.Empty(Name) with
        {
            TimestampUtc = nowUtc,
            UsedSampleCount = usedArr.Length,
            RejectedSampleCount = rejectedIds.Length,
            Confidence = confidence,
            Summary = filtered.Quality.Summary
        };

        return filtered;
    }

    private EkfMeasurementUpdateResult UpdateScalarState(
        int stateIdx,
        double measurement,
        double noiseStd,
        double mahaGate,
        bool isAngle,
        string tag)
    {
        if (!double.IsFinite(measurement))
        {
            RejectedOutlierCount++;
            return new EkfMeasurementUpdateResult(false, double.PositiveInfinity, $"{tag}_NON_FINITE");
        }

        double r = noiseStd * noiseStd;
        double innov = isAngle ? WrapAngleRad(measurement - _x[stateIdx]) : (measurement - _x[stateIdx]);
        double s = _p[stateIdx, stateIdx] + r;
        if (s <= 1e-18 || !double.IsFinite(s))
        {
            RejectedOutlierCount++;
            return new EkfMeasurementUpdateResult(false, double.PositiveInfinity, $"{tag}_SINGULAR");
        }

        double mahaSq = (innov * innov) / s;
        LastMahalanobisDistanceSq = mahaSq;
        if (!double.IsFinite(mahaSq) || mahaSq > mahaGate)
        {
            RejectedOutlierCount++;
            return new EkfMeasurementUpdateResult(false, mahaSq, $"{tag}_OUTLIER({mahaSq:F2}>{mahaGate:F2})");
        }

        var k = new double[N];
        for (int i = 0; i < N; i++)
        {
            k[i] = _p[i, stateIdx] / s;
            _x[i] += k[i] * innov;
        }
        _x[6] = WrapAngleRad(_x[6]);
        _x[7] = WrapAngleRad(_x[7]);
        _x[8] = WrapAngleRad(_x[8]);

        // Joseph-form scalar update: P = (I - k h^T) P (I - k h^T)^T + r * k k^T
        var iMinusKh = IdentityMatrix(N);
        for (int i = 0; i < N; i++)
            iMinusKh[i, stateIdx] -= k[i];

        var tmp = Multiply(iMinusKh, _p);
        var pNext = MultiplyTransposeB(tmp, iMinusKh);
        for (int i = 0; i < N; i++)
            for (int j = 0; j < N; j++)
                pNext[i, j] += r * k[i] * k[j];

        _p = Symmetrize(pNext);
        return new EkfMeasurementUpdateResult(true, mahaSq, $"{tag}_ACCEPTED");
    }

    private double[,] Symmetrize(double[,] m)
    {
        var outM = new double[N, N];
        for (int i = 0; i < N; i++)
        {
            outM[i, i] = Math.Max(_options.MinVarianceFloor, m[i, i]);
            for (int j = i + 1; j < N; j++)
            {
                double avg = 0.5 * (m[i, j] + m[j, i]);
                outM[i, j] = avg;
                outM[j, i] = avg;
            }
        }
        return outM;
    }

    private static double[,] IdentityMatrix(int n)
    {
        var m = new double[n, n];
        for (int i = 0; i < n; i++) m[i, i] = 1.0;
        return m;
    }

    private static double[,] Multiply(double[,] a, double[,] b)
    {
        var res = new double[N, N];
        for (int i = 0; i < N; i++)
        {
            for (int k = 0; k < N; k++)
            {
                double aik = a[i, k];
                if (aik == 0.0) continue;
                for (int j = 0; j < N; j++)
                    res[i, j] += aik * b[k, j];
            }
        }
        return res;
    }

    private static double[,] MultiplyTransposeB(double[,] a, double[,] b)
    {
        var res = new double[N, N];
        for (int i = 0; i < N; i++)
        {
            for (int j = 0; j < N; j++)
            {
                double sum = 0.0;
                for (int k = 0; k < N; k++)
                    sum += a[i, k] * b[j, k];
                res[i, j] = sum;
            }
        }
        return res;
    }

    private static double WrapAngleRad(double a)
    {
        double w = (a + Math.PI) % (2.0 * Math.PI);
        if (w < 0.0) w += 2.0 * Math.PI;
        return w - Math.PI;
    }
}
