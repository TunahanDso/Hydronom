using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Fusion.Diagnostics;
using Hydronom.Core.Fusion.Models;
using Hydronom.Core.Fusion.Quality;
using Hydronom.Core.Perception.Localization;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Depth.Models;
using Hydronom.Core.Sensors.Dvl.Models;
using Hydronom.Core.Sensors.Encoder.Models;
using Hydronom.Core.Sensors.Gps.Models;
using Hydronom.Core.Sensors.Imu.Models;
using Hydronom.Core.State.Models;

namespace Hydronom.Core.Fusion.Estimation;

public sealed record GnssDeniedEskfOptions
{
    public bool EnableDvlAiding { get; init; } = true;
    public bool EnableWheelOdometryAiding { get; init; } = true;
    public bool EnableDepthOrBaroAiding { get; init; } = true;
    public bool EnableZupt { get; init; } = true;
    public bool EnableVisualOdometry { get; init; } = true;
    public bool EnableHealthAndMahalanobisGating { get; init; } = true;

    public double WheelRadiusMeters { get; init; } = 0.22;
    public double AccelNoiseStdMps2 { get; init; } = 0.12;
    public double GyroNoiseStdRadSec { get; init; } = 0.012;
    public double AccelBiasRandomWalk { get; init; } = 0.015;
    public double GyroBiasRandomWalk { get; init; } = 0.002;
    public double GpsPosNoiseStdM { get; init; } = 0.85;
    public double GpsVelNoiseStdMps { get; init; } = 0.35;
    public double DvlBottomLockNoiseStdMps { get; init; } = 0.06;
    public double WheelOdomNoiseStdMps { get; init; } = 0.10;
    public double DepthOrBaroNoiseStdM { get; init; } = 0.15;
    public double ImuAttitudeNoiseStdRad { get; init; } = 0.035;
    public double ZuptVelocityStdMps { get; init; } = 0.02;
    public double ZuptAccelToleranceMps2 { get; init; } = 0.18;
    public double ZuptGyroToleranceRadSec { get; init; } = 0.025;
    public double MahalanobisGate1D { get; init; } = 10.828; // chi2(1, 0.999)
    public double MahalanobisGate2D { get; init; } = 13.816; // chi2(2, 0.999)
    public double MahalanobisGate3D { get; init; } = 16.266; // chi2(3, 0.999)
    public double MaxHealthyHorizontalStdM { get; init; } = 35.0;
}

/// <summary>
/// P13.2 Section 3: Platform-independent 15-state Error-State Kalman Filter (ESKF) for GNSS-denied
/// and multi-sensor localization.
///
/// State vector (15):
///   [0..2]  Position World (px, py, pz) [m]
///   [3..5]  Velocity World (vx, vy, vz) [m/s]
///   [6..8]  Attitude Euler (roll, pitch, yaw) [rad]
///   [9..11] Accelerometer Bias Body (bax, bay, baz) [m/s^2]
///   [12..14] Gyroscope Bias Body (bgx, bgy, bgz) [rad/s]
///
/// Architectural guarantees:
/// - Inherits production StateEstimator and runs directly inside Hydronom.Runtime.StateEstimatorRunner.
/// - Preserves symmetric PSD covariance via Joseph-form updates.
/// - Explicitly reports unobservable axes and decays confidence monotonically as covariance grows.
/// - NEVER fabricates fake GNSS, velocity, or position observations when sensors are unavailable.
/// </summary>
public sealed class GnssDeniedErrorStateKalmanEstimator : StateEstimator
{
    private const int Dim = 15;
    private const double GravityMps2 = 9.80665;
    private const double DegToRad = Math.PI / 180.0;
    private const double RadToDeg = 180.0 / Math.PI;

    private readonly GnssDeniedEskfOptions _opt;
    private readonly IVisualOdometryAdapter? _visualOdometry;
    private readonly double[] _x = new double[Dim];
    private double[,] _p = new double[Dim, Dim];

    private bool _initialized;
    private DateTime _lastTimestampUtc;
    private DateTime? _lastGnssFixUtc;
    private DateTime? _outageStartedUtc;
    private double _lastReacquisitionTimeS;
    private int _stationaryStreak;
    private long _rejectedUpdates;
    private string _lastVehicleId = "UNKNOWN";
    private string _lastFrameId = "map";

    private LocalizationHealthSnapshot? _lastHealthSnapshot;

    public GnssDeniedErrorStateKalmanEstimator(
        GnssDeniedEskfOptions? options = null,
        IVisualOdometryAdapter? visualOdometry = null,
        string? nameOverride = null)
        : base(string.IsNullOrWhiteSpace(nameOverride) ? "gnss_denied_eskf_estimator" : nameOverride)
    {
        _opt = options ?? new GnssDeniedEskfOptions();
        _visualOdometry = visualOdometry;
        ResetCovariance(posVar: 9.0, velVar: 2.0, attVar: 0.15, accBiasVar: 0.04, gyroBiasVar: 0.002);
    }

    public bool IsInitialized => _initialized;
    public long RejectedMeasurementCount => _rejectedUpdates;
    public double LastReacquisitionTimeSeconds => _lastReacquisitionTimeS;
    public Vec3 EstimatedPositionWorld => new(_x[0], _x[1], _x[2]);
    public Vec3 EstimatedVelocityWorld => new(_x[3], _x[4], _x[5]);
    public Vec3 EstimatedAttitudeDeg => new(_x[6] * RadToDeg, _x[7] * RadToDeg, _x[8] * RadToDeg);
    public Vec3 EstimatedAccelBias => new(_x[9], _x[10], _x[11]);
    public Vec3 EstimatedGyroBias => new(_x[12], _x[13], _x[14]);
    public LocalizationHealthSnapshot? LastHealthSnapshot => _lastHealthSnapshot;

    public void InitializeState(
        string vehicleId,
        string frameId,
        Vec3 positionWorld,
        Vec3 velocityWorld,
        Vec3 attitudeDeg,
        DateTime timestampUtc,
        double initialPosStdM = 0.5,
        double initialVelStdMps = 0.2)
    {
        _lastVehicleId = string.IsNullOrWhiteSpace(vehicleId) ? "UNKNOWN" : vehicleId.Trim();
        _lastFrameId = string.IsNullOrWhiteSpace(frameId) ? "map" : frameId.Trim();
        _x[0] = positionWorld.X; _x[1] = positionWorld.Y; _x[2] = positionWorld.Z;
        _x[3] = velocityWorld.X; _x[4] = velocityWorld.Y; _x[5] = velocityWorld.Z;
        _x[6] = WrapRad(attitudeDeg.X * DegToRad);
        _x[7] = WrapRad(attitudeDeg.Y * DegToRad);
        _x[8] = WrapRad(attitudeDeg.Z * DegToRad);
        for (int i = 9; i < Dim; i++) _x[i] = 0.0;

        ResetCovariance(
            posVar: Math.Max(1e-4, initialPosStdM * initialPosStdM),
            velVar: Math.Max(1e-4, initialVelStdMps * initialVelStdMps),
            attVar: 0.04 * 0.04,
            accBiasVar: 0.05 * 0.05,
            gyroBiasVar: 0.008 * 0.008);

        _lastTimestampUtc = DateTime.SpecifyKind(timestampUtc, DateTimeKind.Utc);
        _lastGnssFixUtc = _lastTimestampUtc;
        _outageStartedUtc = null;
        _initialized = true;
    }

    /// <summary>
    /// Computes 3D Position Normalized Estimation Error Squared (NEES = e^T * P_pos^-1 * e) for
    /// empirical covariance consistency testing (chi2(df=3): 95% upper bound = 7.815).
    /// </summary>
    public double ComputePositionNees(Vec3 truePositionWorld)
    {
        double ex = _x[0] - truePositionWorld.X;
        double ey = _x[1] - truePositionWorld.Y;
        double ez = _x[2] - truePositionWorld.Z;
        double vx = Math.Max(1e-6, _p[0, 0]);
        double vy = Math.Max(1e-6, _p[1, 1]);
        double vz = Math.Max(1e-6, _p[2, 2]);
        return (ex * ex) / vx + (ey * ey) / vy + (ez * ez) / vz;
    }

    public override FusedState? Fuse(
        IReadOnlyList<SensorSample> samples,
        FusionContext context)
    {
        var safeContext = context.Sanitized();
        var input = samples ?? Array.Empty<SensorSample>();
        var nowUtc = DateTime.SpecifyKind(safeContext.TimestampUtc, DateTimeKind.Utc);
        _lastVehicleId = safeContext.VehicleId;
        _lastFrameId = safeContext.FrameId;

        var used = new List<SensorSample>();
        var rejected = new List<string>();
        var activeSensors = new List<string>();
        var faultedSensors = new List<string>();

        // Extract valid, non-stale samples by kind (never fabricates missing sensors!)
        SensorSample? gpsSample = null;
        SensorSample? imuSample = null;
        SensorSample? depthSample = null;
        SensorSample? dvlSample = null;
        SensorSample? wheelSample = null;

        foreach (var s in input)
        {
            if (!s.IsValid || s.IsStale(safeContext.MaxSampleAgeMs, nowUtc))
            {
                rejected.Add(s.SampleId);
                faultedSensors.Add($"{s.Sensor.SensorId}:INVALID_OR_STALE");
                continue;
            }

            if (_opt.EnableHealthAndMahalanobisGating && s.Quality.Confidence < 0.15)
            {
                rejected.Add(s.SampleId);
                faultedSensors.Add($"{s.Sensor.SensorId}:LOW_HEALTH_CONFIDENCE");
                _rejectedUpdates++;
                continue;
            }

            switch (s.DataKind)
            {
                case SensorDataKind.Gps when s.Data is GpsSampleData g && g.IsFinite && g.HasLocalPosition:
                    gpsSample = s;
                    break;
                case SensorDataKind.Imu when s.Data is ImuSampleData im && im.IsFinite:
                    imuSample = s;
                    break;
                case SensorDataKind.Depth when s.Data is DepthSampleData dp && dp.Valid && dp.IsFinite:
                    depthSample = s;
                    break;
                case SensorDataKind.Dvl when s.Data is DvlSampleData dv && dv.IsFinite:
                    dvlSample = s;
                    break;
                case SensorDataKind.WheelEncoder or SensorDataKind.Encoder when s.Data is EncoderSampleData:
                    wheelSample = s;
                    break;
                default:
                    rejected.Add(s.SampleId);
                    break;
            }
        }

        // First initialization requires either explicit InitializeState() or a valid GNSS fix
        if (!_initialized)
        {
            if (gpsSample is { Data: GpsSampleData gInit })
            {
                double initYaw = imuSample is { Data: ImuSampleData imInit } && imInit.YawDeg.HasValue
                    ? imInit.YawDeg.Value
                    : (gInit.CourseDeg ?? 0.0);
                double spd = gInit.SpeedMps ?? 0.0;
                double crsRad = (gInit.CourseDeg ?? initYaw) * DegToRad;
                InitializeState(
                    safeContext.VehicleId, safeContext.FrameId,
                    new Vec3(gInit.X!.Value, gInit.Y!.Value, gInit.Z ?? gInit.AltitudeMeters ?? 0.0),
                    new Vec3(spd * Math.Cos(crsRad), spd * Math.Sin(crsRad), 0.0),
                    new Vec3(0, 0, initYaw),
                    nowUtc,
                    initialPosStdM: Math.Max(0.5, _opt.GpsPosNoiseStdM * (gInit.Hdop ?? 1.0)),
                    initialVelStdMps: _opt.GpsVelNoiseStdMps);
            }
            else
            {
                BuildUnavailableDiagnostics(input, rejected, faultedSensors, nowUtc,
                    "ESKF uninitialized and no GNSS anchor available.");
                return null;
            }
        }

        double dt = Math.Max(0.0, (nowUtc - _lastTimestampUtc).TotalSeconds);
        if (dt > 10.0) dt = 10.0; // Bound step to prevent numerical blow-up on large pauses

        // 1. IMU Prediction Step (Inertial Propagation + Error Covariance Growth)
        bool hasImu = false;
        Vec3? rawAccelBody = null;
        Vec3? rawGyroBody = null;
        if (imuSample is { Data: ImuSampleData imu })
        {
            hasImu = true;
            used.Add(imuSample.Value);
            activeSensors.Add(imuSample.Value.Sensor.SensorId);
            rawAccelBody = new Vec3(imu.Ax, imu.Ay, imu.Az);
            rawGyroBody = new Vec3(imu.GxRadSec, imu.GyRadSec, imu.GzRadSec);

            if (dt > 1e-6)
                PredictWithImu(dt, rawAccelBody.Value, rawGyroBody.Value);

            // Attitude aiding (gravity-referenced roll/pitch, and optional AHRS yaw)
            if (imu.RollDeg.HasValue)
                ScalarAngleUpdate(6, imu.RollDeg.Value * DegToRad, _opt.ImuAttitudeNoiseStdRad, gateCheck: _opt.EnableHealthAndMahalanobisGating);
            if (imu.PitchDeg.HasValue)
                ScalarAngleUpdate(7, imu.PitchDeg.Value * DegToRad, _opt.ImuAttitudeNoiseStdRad, gateCheck: _opt.EnableHealthAndMahalanobisGating);
            if (imu.YawDeg.HasValue)
                ScalarAngleUpdate(8, imu.YawDeg.Value * DegToRad, _opt.ImuAttitudeNoiseStdRad * 1.4, gateCheck: _opt.EnableHealthAndMahalanobisGating);
        }
        else if (dt > 1e-6)
        {
            // Constant-velocity coasting without IMU (higher process noise!)
            PredictConstantVelocity(dt);
        }

        // 2. Depth / Barometric Altitude Update (Vertical Z Constraint)
        bool hasVerticalAiding = false;
        if (_opt.EnableDepthOrBaroAiding && depthSample is { Data: DepthSampleData depth })
        {
            double zMeas = depth.AltitudeMeters.HasValue ? depth.AltitudeMeters.Value : -depth.DepthMeters;
            double zStd = _opt.DepthOrBaroNoiseStdM / Math.Max(0.25, depthSample.Value.Quality.Confidence);
            if (ScalarLinearUpdate(2, zMeas, zStd, _opt.MahalanobisGate1D, _opt.EnableHealthAndMahalanobisGating))
            {
                hasVerticalAiding = true;
                used.Add(depthSample.Value);
                activeSensors.Add(depthSample.Value.Sensor.SensorId);
            }
            else
            {
                rejected.Add(depthSample.Value.SampleId);
                faultedSensors.Add($"{depthSample.Value.Sensor.SensorId}:DEPTH_OUTLIER");
            }
        }

        // 3. DVL Velocity Update (DERUN Underwater Bottom-Lock / Degraded Water-Track)
        bool hasDvlAiding = false;
        if (_opt.EnableDvlAiding && dvlSample is { Data: DvlSampleData dvl })
        {
            if (dvl.BottomLock)
            {
                var vWorld = RotateBodyToWorld(new Vec3(dvl.ForwardMps, dvl.LeftMps, dvl.UpMps), _x[6], _x[7], _x[8]);
                double vStd = _opt.DvlBottomLockNoiseStdMps / Math.Max(0.25, dvlSample.Value.Quality.Confidence);
                bool okX = ScalarLinearUpdate(3, vWorld.X, vStd, _opt.MahalanobisGate1D, _opt.EnableHealthAndMahalanobisGating);
                bool okY = ScalarLinearUpdate(4, vWorld.Y, vStd, _opt.MahalanobisGate1D, _opt.EnableHealthAndMahalanobisGating);
                bool okZ = ScalarLinearUpdate(5, vWorld.Z, vStd * 1.3, _opt.MahalanobisGate1D, _opt.EnableHealthAndMahalanobisGating);
                if (okX || okY || okZ)
                {
                    hasDvlAiding = true;
                    used.Add(dvlSample.Value);
                    activeSensors.Add($"{dvlSample.Value.Sensor.SensorId}:bottom_lock");
                }
                else
                {
                    rejected.Add(dvlSample.Value.SampleId);
                    faultedSensors.Add($"{dvlSample.Value.Sensor.SensorId}:DVL_OUTLIER");
                }
            }
            else
            {
                // Water-track or no bottom lock: do NOT silently treat as bottom-lock!
                rejected.Add(dvlSample.Value.SampleId);
                faultedSensors.Add($"{dvlSample.Value.Sensor.SensorId}:NO_BOTTOM_LOCK");
            }
        }

        // 4. Wheel Odometry Update (ARAZI Ground Velocity + Non-Holonomic Lateral Constraint)
        bool hasWheelAiding = false;
        if (_opt.EnableWheelOdometryAiding && wheelSample is { Data: EncoderSampleData enc })
        {
            double? bodyForwardMps = null;
            if (enc.VelocityRadSec.HasValue)
                bodyForwardMps = enc.VelocityRadSec.Value * _opt.WheelRadiusMeters;
            else if (enc.Rpm.HasValue)
                bodyForwardMps = (enc.Rpm.Value * 2.0 * Math.PI / 60.0) * _opt.WheelRadiusMeters;

            if (bodyForwardMps.HasValue && double.IsFinite(bodyForwardMps.Value))
            {
                var vWorld = RotateBodyToWorld(new Vec3(bodyForwardMps.Value, 0.0, 0.0), _x[6], _x[7], _x[8]);
                // Scale uncertainty inversely with reported quality (high slip/mud lowers confidence)
                double odomStd = _opt.WheelOdomNoiseStdMps / Math.Max(0.20, wheelSample.Value.Quality.Confidence);
                // Mahalanobis gating catches sudden wheel spin (patinaj) against IMU-predicted velocity!
                bool okX = ScalarLinearUpdate(3, vWorld.X, odomStd, _opt.MahalanobisGate1D, _opt.EnableHealthAndMahalanobisGating);
                bool okY = ScalarLinearUpdate(4, vWorld.Y, odomStd * 1.4, _opt.MahalanobisGate1D, _opt.EnableHealthAndMahalanobisGating);
                if (okX || okY)
                {
                    hasWheelAiding = true;
                    used.Add(wheelSample.Value);
                    activeSensors.Add(wheelSample.Value.Sensor.SensorId);
                }
                else
                {
                    rejected.Add(wheelSample.Value.SampleId);
                    faultedSensors.Add($"{wheelSample.Value.Sensor.SensorId}:WHEEL_SLIP_OR_PATINAJ_REJECTED");
                }
            }
        }

        // 5. Visual Odometry Adapter Update (Extensible VO Hook)
        bool hasVoAiding = false;
        if (_opt.EnableVisualOdometry && _visualOdometry is not null && _visualOdometry.IsReady &&
            _visualOdometry.TryConsumeLatestDelta(nowUtc, out var voDelta) && voDelta is not null && voDelta.Valid && voDelta.IsFinite)
        {
            double voDt = Math.Max(0.01, (voDelta.ToTimestampUtc - voDelta.FromTimestampUtc).TotalSeconds);
            var voVelBody = new Vec3(voDelta.DeltaPositionBodyM.X / voDt, voDelta.DeltaPositionBodyM.Y / voDt, voDelta.DeltaPositionBodyM.Z / voDt);
            var voVelWorld = RotateBodyToWorld(voVelBody, _x[6], _x[7], _x[8]);
            double velStd = Math.Max(0.05, voDelta.PositionStdM / voDt);

            bool vxOk = ScalarLinearUpdate(3, voVelWorld.X, velStd, _opt.MahalanobisGate1D, _opt.EnableHealthAndMahalanobisGating);
            bool vyOk = ScalarLinearUpdate(4, voVelWorld.Y, velStd, _opt.MahalanobisGate1D, _opt.EnableHealthAndMahalanobisGating);
            bool vzOk = ScalarLinearUpdate(5, voVelWorld.Z, velStd * 1.2, _opt.MahalanobisGate1D, _opt.EnableHealthAndMahalanobisGating);
            if (vxOk || vyOk || vzOk)
            {
                hasVoAiding = true;
                activeSensors.Add($"vo:{_visualOdometry.AdapterName}");
            }
        }

        // 6. Zero Velocity Update (ZUPT) when platform is physically stationary
        bool zuptApplied = false;
        if (_opt.EnableZupt && rawAccelBody.HasValue && rawGyroBody.HasValue)
        {
            double accNorm = Math.Sqrt(
                rawAccelBody.Value.X * rawAccelBody.Value.X +
                rawAccelBody.Value.Y * rawAccelBody.Value.Y +
                rawAccelBody.Value.Z * rawAccelBody.Value.Z);
            double gyroNorm = Math.Sqrt(
                rawGyroBody.Value.X * rawGyroBody.Value.X +
                rawGyroBody.Value.Y * rawGyroBody.Value.Y +
                rawGyroBody.Value.Z * rawGyroBody.Value.Z);
            bool wheelConfirmsZero = wheelSample is { Data: EncoderSampleData wEnc } &&
                                     wEnc.VelocityRadSec.HasValue &&
                                     Math.Abs(wEnc.VelocityRadSec.Value * _opt.WheelRadiusMeters) < 0.05;
            bool speedNearZero = Math.Sqrt(_x[3] * _x[3] + _x[4] * _x[4] + _x[5] * _x[5]) < 0.45 || wheelConfirmsZero;

            if (Math.Abs(accNorm - GravityMps2) < _opt.ZuptAccelToleranceMps2 &&
                gyroNorm < _opt.ZuptGyroToleranceRadSec &&
                speedNearZero)
            {
                _stationaryStreak++;
                if (_stationaryStreak >= 2)
                {
                    ScalarLinearUpdate(3, 0.0, _opt.ZuptVelocityStdMps, _opt.MahalanobisGate1D, gateCheck: false);
                    ScalarLinearUpdate(4, 0.0, _opt.ZuptVelocityStdMps, _opt.MahalanobisGate1D, gateCheck: false);
                    ScalarLinearUpdate(5, 0.0, _opt.ZuptVelocityStdMps, _opt.MahalanobisGate1D, gateCheck: false);
                    // Also observe gyro bias while stationary!
                    ScalarLinearUpdate(12, rawGyroBody.Value.X, 0.006, _opt.MahalanobisGate1D, gateCheck: false);
                    ScalarLinearUpdate(13, rawGyroBody.Value.Y, 0.006, _opt.MahalanobisGate1D, gateCheck: false);
                    ScalarLinearUpdate(14, rawGyroBody.Value.Z, 0.006, _opt.MahalanobisGate1D, gateCheck: false);
                    zuptApplied = true;
                    activeSensors.Add("zupt");
                }
            }
            else
            {
                _stationaryStreak = 0;
            }
        }

        // 7. GNSS Position & Velocity Measurement Update + Graceful Re-Acquisition
        bool hasGnss = false;
        bool reacquiring = false;
        if (gpsSample is { Data: GpsSampleData gps })
        {
            double outageSoFar = _outageStartedUtc.HasValue ? Math.Max(0.0, (nowUtc - _outageStartedUtc.Value).TotalSeconds) : 0.0;
            bool isReacquiring = outageSoFar > 1.0;
            double hdop = Math.Max(0.7, gps.Hdop ?? 1.2);
            double gpsStdXY = _opt.GpsPosNoiseStdM * hdop;
            double gpsStdZ = gpsStdXY * 1.6;
            double gateScale = isReacquiring ? 4.0 : 1.0;

            bool pxOk = ScalarLinearUpdate(0, gps.X!.Value, gpsStdXY, _opt.MahalanobisGate1D * gateScale, _opt.EnableHealthAndMahalanobisGating && !isReacquiring);
            bool pyOk = ScalarLinearUpdate(1, gps.Y!.Value, gpsStdXY, _opt.MahalanobisGate1D * gateScale, _opt.EnableHealthAndMahalanobisGating && !isReacquiring);
            if (gps.Z.HasValue)
                ScalarLinearUpdate(2, gps.Z.Value, gpsStdZ, _opt.MahalanobisGate1D * gateScale, _opt.EnableHealthAndMahalanobisGating && !isReacquiring);

            if (gps.SpeedMps.HasValue && gps.CourseDeg.HasValue)
            {
                double crs = gps.CourseDeg.Value * DegToRad;
                ScalarLinearUpdate(3, gps.SpeedMps.Value * Math.Cos(crs), _opt.GpsVelNoiseStdMps * hdop, _opt.MahalanobisGate1D * gateScale, _opt.EnableHealthAndMahalanobisGating && !isReacquiring);
                ScalarLinearUpdate(4, gps.SpeedMps.Value * Math.Sin(crs), _opt.GpsVelNoiseStdMps * hdop, _opt.MahalanobisGate1D * gateScale, _opt.EnableHealthAndMahalanobisGating && !isReacquiring);
            }

            if (pxOk || pyOk)
            {
                hasGnss = true;
                if (isReacquiring)
                {
                    _lastReacquisitionTimeS = Math.Max(0.0, (nowUtc - _outageStartedUtc!.Value).TotalSeconds);
                    reacquiring = true;
                }
                _lastGnssFixUtc = nowUtc;
                _outageStartedUtc = null;
                used.Add(gpsSample.Value);
                activeSensors.Add(gpsSample.Value.Sensor.SensorId);
            }
            else
            {
                rejected.Add(gpsSample.Value.SampleId);
                faultedSensors.Add($"{gpsSample.Value.Sensor.SensorId}:GNSS_OUTLIER");
            }
        }
        else if (_outageStartedUtc is null && _lastGnssFixUtc.HasValue)
        {
            _outageStartedUtc = _lastGnssFixUtc;
        }

        _lastTimestampUtc = nowUtc;

        double outageDurationS = hasGnss
            ? 0.0
            : (_lastGnssFixUtc.HasValue ? Math.Max(0.0, (nowUtc - _lastGnssFixUtc.Value).TotalSeconds) : 0.0);

        // 8. Compute Explicit Per-Axis Observability, Health Mode, and Covariance-Coupled Confidence
        var covSummary = BuildCovarianceSummary();
        var obs = BuildObservability(hasGnss, hasVerticalAiding, hasDvlAiding, hasWheelAiding, hasVoAiding, zuptApplied, hasImu);
        var healthMode = DetermineHealthMode(hasGnss, reacquiring, hasDvlAiding || hasWheelAiding || hasVoAiding, zuptApplied, covSummary.HorizontalPositionStdM);
        double confidence = ComputeCovarianceConfidence(hasGnss, hasDvlAiding || hasWheelAiding || hasVoAiding || zuptApplied, covSummary.HorizontalPositionStdM, covSummary.PositionStdZM);

        string summary = $"ESKF[{healthMode}] outage={outageDurationS:F1}s xyStd={covSummary.HorizontalPositionStdM:F2}m zStd={covSummary.PositionStdZM:F2}m aiding=[{string.Join(",", activeSensors)}]";

        _lastHealthSnapshot = new LocalizationHealthSnapshot(
            VehicleId: safeContext.VehicleId,
            EstimatorName: Name,
            TimestampUtc: nowUtc,
            HealthMode: healthMode,
            EstimateAvailable: true,
            Confidence01: confidence,
            GnssOutageDurationSeconds: outageDurationS,
            IsReacquiringGnss: reacquiring,
            Observability: obs,
            Covariance: covSummary,
            ActiveAidingSensors: activeSensors,
            FaultedOrRejectedSensors: faultedSensors,
            DiagnosticsSummary: summary);

        double rollRateDegSec = rawGyroBody.HasValue ? rawGyroBody.Value.X * RadToDeg : 0.0;
        double pitchRateDegSec = rawGyroBody.HasValue ? rawGyroBody.Value.Y * RadToDeg : 0.0;
        double yawRateDegSec = rawGyroBody.HasValue ? rawGyroBody.Value.Z * RadToDeg : 0.0;
        double yawDeg = WrapRad(_x[8]) * RadToDeg;

        var pose = new VehiclePose(_x[0], _x[1], _x[2], yawDeg, safeContext.FrameId);
        var twist = new VehicleTwist(_x[3], _x[4], _x[5], yawRateDegSec);
        var attitude = new VehicleAttitude(_x[6] * RadToDeg, _x[7] * RadToDeg, yawDeg, rollRateDegSec, pitchRateDegSec, yawRateDegSec);

        double freshnessMs = used.Count > 0
            ? Math.Max(0.0, used.Max(u => (nowUtc - u.TimestampUtc).TotalMilliseconds))
            : 0.0;
        var quality = new FusionQuality(
            Valid: true,
            Confidence: confidence,
            InputFreshnessMs: freshnessMs,
            UsedSampleCount: used.Count,
            RejectedSampleCount: rejected.Count,
            Summary: summary);

        var fused = new FusedState(
            VehicleId: safeContext.VehicleId,
            TimestampUtc: nowUtc,
            Pose: pose,
            Twist: twist,
            Attitude: attitude,
            Quality: quality,
            FrameId: safeContext.FrameId,
            InputSampleIds: used.Select(u => u.SampleId).ToArray(),
            TraceId: safeContext.TraceId);

        LastDiagnostics = new FusionDiagnostics(
            FusionEngineName: Name,
            TimestampUtc: nowUtc,
            InputSampleCount: input.Count,
            UsedSampleCount: used.Count,
            RejectedSampleCount: rejected.Count,
            UsedSensorIds: used.Select(u => u.Sensor.SensorId).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            RejectedSampleIds: rejected,
            Confidence: confidence,
            ProducedCandidate: true,
            Summary: summary).Sanitized();

        return fused;
    }

    private void PredictWithImu(double dt, Vec3 accelBody, Vec3 gyroBody)
    {
        // Bias-corrected body measurements
        var corrAccBody = new Vec3(accelBody.X - _x[9], accelBody.Y - _x[10], accelBody.Z - _x[11]);
        var corrGyroBody = new Vec3(gyroBody.X - _x[12], gyroBody.Y - _x[13], gyroBody.Z - _x[14]);

        // Rotate specific force into ENU world frame and remove gravity (+9.80665 on +Z up for stationary specific force)
        var accWorld = RotateBodyToWorld(corrAccBody, _x[6], _x[7], _x[8]);
        var linAccWorld = new Vec3(accWorld.X, accWorld.Y, accWorld.Z - GravityMps2);

        // Kinematics update
        _x[0] += _x[3] * dt + 0.5 * linAccWorld.X * dt * dt;
        _x[1] += _x[4] * dt + 0.5 * linAccWorld.Y * dt * dt;
        _x[2] += _x[5] * dt + 0.5 * linAccWorld.Z * dt * dt;
        _x[3] += linAccWorld.X * dt;
        _x[4] += linAccWorld.Y * dt;
        _x[5] += linAccWorld.Z * dt;
        _x[6] = WrapRad(_x[6] + corrGyroBody.X * dt);
        _x[7] = WrapRad(_x[7] + corrGyroBody.Y * dt);
        _x[8] = WrapRad(_x[8] + corrGyroBody.Z * dt);

        // Linearized error-state transition F (15x15)
        var f = Identity(Dim);
        // dp/dv = I * dt
        f[0, 3] = dt; f[1, 4] = dt; f[2, 5] = dt;
        // dv/db_a = -R * dt (approximated via current yaw/pitch/roll rotation)
        var r = RotationMatrix(_x[6], _x[7], _x[8]);
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
                f[3 + i, 9 + j] = -r[i, j] * dt;
        // datt/db_g = -I * dt
        f[6, 12] = -dt; f[7, 13] = -dt; f[8, 14] = -dt;

        PropagateCovariance(f, dt, imuAvailable: true);
    }

    private void PredictConstantVelocity(double dt)
    {
        _x[0] += _x[3] * dt;
        _x[1] += _x[4] * dt;
        _x[2] += _x[5] * dt;

        var f = Identity(Dim);
        f[0, 3] = dt; f[1, 4] = dt; f[2, 5] = dt;
        PropagateCovariance(f, dt, imuAvailable: false);
    }

    private void PropagateCovariance(double[,] f, double dt, bool imuAvailable)
    {
        var fp = Multiply(f, _p);
        var nextP = MultiplyTransposeB(fp, f);

        double accStd = imuAvailable ? _opt.AccelNoiseStdMps2 : 1.2;
        double gyroStd = imuAvailable ? _opt.GyroNoiseStdRadSec : 0.15;
        double qPos = 0.25 * accStd * accStd * dt * dt * dt + 0.002 * dt;
        double qVel = accStd * accStd * dt;
        double qAtt = gyroStd * gyroStd * dt;
        double qBa = _opt.AccelBiasRandomWalk * _opt.AccelBiasRandomWalk * dt;
        double qBg = _opt.GyroBiasRandomWalk * _opt.GyroBiasRandomWalk * dt;

        for (int i = 0; i < 3; i++)
        {
            nextP[i, i] += qPos;
            nextP[3 + i, 3 + i] += qVel;
            nextP[6 + i, 6 + i] += qAtt;
            nextP[9 + i, 9 + i] += qBa;
            nextP[12 + i, 12 + i] += qBg;
        }

        EnforceSymmetryAndFloor(nextP);
        _p = nextP;
    }

    private bool ScalarLinearUpdate(int stateIndex, double measurement, double measStd, double mahalanobisGate, bool gateCheck)
    {
        if (!double.IsFinite(measurement) || !double.IsFinite(measStd) || measStd <= 0)
            return false;

        double rVar = measStd * measStd;
        double innov = measurement - _x[stateIndex];
        double sVar = _p[stateIndex, stateIndex] + rVar;
        if (sVar <= 1e-12) return false;

        double mahaSq = (innov * innov) / sVar;
        if (gateCheck && mahaSq > mahalanobisGate)
        {
            _rejectedUpdates++;
            return false;
        }

        ApplyScalarJosephUpdate(stateIndex, innov, sVar, rVar);
        return true;
    }

    private bool ScalarAngleUpdate(int stateIndex, double measuredRad, double measStdRad, bool gateCheck)
    {
        if (!double.IsFinite(measuredRad) || !double.IsFinite(measStdRad) || measStdRad <= 0)
            return false;

        double rVar = measStdRad * measStdRad;
        double innov = WrapRad(measuredRad - _x[stateIndex]);
        double sVar = _p[stateIndex, stateIndex] + rVar;
        if (sVar <= 1e-12) return false;

        double mahaSq = (innov * innov) / sVar;
        if (gateCheck && mahaSq > _opt.MahalanobisGate1D)
        {
            _rejectedUpdates++;
            return false;
        }

        ApplyScalarJosephUpdate(stateIndex, innov, sVar, rVar);
        _x[stateIndex] = WrapRad(_x[stateIndex]);
        return true;
    }

    private void ApplyScalarJosephUpdate(int idx, double innov, double sVar, double rVar)
    {
        var k = new double[Dim];
        for (int i = 0; i < Dim; i++)
            k[i] = _p[i, idx] / sVar;

        for (int i = 0; i < Dim; i++)
            _x[i] += k[i] * innov;

        // Joseph-form update for H = e_idx^T: P_new = (I - K H) P (I - K H)^T + K R K^T
        var iKh = Identity(Dim);
        for (int i = 0; i < Dim; i++)
            iKh[i, idx] -= k[i];

        var tmp = Multiply(iKh, _p);
        var nextP = MultiplyTransposeB(tmp, iKh);
        for (int i = 0; i < Dim; i++)
            for (int j = 0; j < Dim; j++)
                nextP[i, j] += k[i] * rVar * k[j];

        EnforceSymmetryAndFloor(nextP);
        _p = nextP;
    }

    private LocalizationCovarianceSummary BuildCovarianceSummary()
    {
        double sx = Math.Sqrt(Math.Max(0.0, _p[0, 0]));
        double sy = Math.Sqrt(Math.Max(0.0, _p[1, 1]));
        double sz = Math.Sqrt(Math.Max(0.0, _p[2, 2]));
        double svx = Math.Sqrt(Math.Max(0.0, _p[3, 3]));
        double svy = Math.Sqrt(Math.Max(0.0, _p[4, 4]));
        double svz = Math.Sqrt(Math.Max(0.0, _p[5, 5]));
        double sr = Math.Sqrt(Math.Max(0.0, _p[6, 6])) * RadToDeg;
        double sp = Math.Sqrt(Math.Max(0.0, _p[7, 7])) * RadToDeg;
        double syaw = Math.Sqrt(Math.Max(0.0, _p[8, 8])) * RadToDeg;
        return new LocalizationCovarianceSummary(sx, sy, sz, svx, svy, svz, sr, sp, syaw, _p[0, 0] + _p[1, 1] + _p[2, 2]);
    }

    private static LocalizationAxisObservability BuildObservability(
        bool hasGnss, bool hasVertical, bool hasDvl, bool hasWheel, bool hasVo, bool zupt, bool hasImu)
    {
        bool hasVelAiding = hasGnss || hasDvl || hasWheel || hasVo || zupt;
        var posXY = hasGnss
            ? AxisObservabilityStatus.Observable
            : (hasDvl || hasWheel || hasVo || zupt ? AxisObservabilityStatus.WeaklyObservable : AxisObservabilityStatus.Unobservable);
        var posZ = (hasGnss || hasVertical) ? AxisObservabilityStatus.Observable : AxisObservabilityStatus.Unobservable;
        var velXY = hasVelAiding ? AxisObservabilityStatus.Observable : AxisObservabilityStatus.Unobservable;
        var velZ = (hasGnss || hasDvl || hasVertical || zupt) ? AxisObservabilityStatus.Observable : AxisObservabilityStatus.WeaklyObservable;
        var rollPitch = hasImu ? AxisObservabilityStatus.Observable : AxisObservabilityStatus.Unobservable;
        var yaw = (hasImu || hasGnss || hasVo) ? AxisObservabilityStatus.Observable : AxisObservabilityStatus.Unobservable;

        var unobs = new List<string>();
        if (posXY == AxisObservabilityStatus.Unobservable) { unobs.Add("PositionX"); unobs.Add("PositionY"); }
        if (posZ == AxisObservabilityStatus.Unobservable) unobs.Add("PositionZ");
        if (velXY == AxisObservabilityStatus.Unobservable) { unobs.Add("VelocityX"); unobs.Add("VelocityY"); }
        if (rollPitch == AxisObservabilityStatus.Unobservable) { unobs.Add("Roll"); unobs.Add("Pitch"); }
        if (yaw == AxisObservabilityStatus.Unobservable) unobs.Add("Yaw");

        string reason = hasGnss
            ? "GNSS+IMU nominal observability."
            : hasDvl || hasWheel || hasVo
                ? "GNSS denied; velocity/vertical aided dead reckoning active, global XY remains unanchored (drifts slowly)."
                : zupt
                    ? "GNSS denied; stationary ZUPT constraining velocity and gyro bias."
                    : "GNSS denied with inertial-only propagation; XY position and velocity are unobservable and drift.";

        return new LocalizationAxisObservability(posXY, posXY, posZ, velXY, velXY, velZ, rollPitch, rollPitch, yaw, unobs, reason);
    }

    private LocalizationHealthMode DetermineHealthMode(bool hasGnss, bool reacquiring, bool hasExternalAiding, bool zupt, double horizStdM)
    {
        if (reacquiring) return LocalizationHealthMode.ReacquiringGnss;
        if (hasGnss) return LocalizationHealthMode.NominalGnss;
        if (horizStdM > _opt.MaxHealthyHorizontalStdM) return LocalizationHealthMode.UnobservableLost;
        if (zupt) return LocalizationHealthMode.ZeroVelocityConstrained;
        if (hasExternalAiding) return LocalizationHealthMode.AidedDeadReckoning;
        return LocalizationHealthMode.InertialOnlyDegrading;
    }

    private static double ComputeCovarianceConfidence(bool hasGnss, bool hasAiding, double horizStdM, double vertStdM)
    {
        double baseConf = hasGnss ? 0.96 : (hasAiding ? 0.84 : 0.65);
        double posPenalty = Math.Exp(-Math.Max(0.0, horizStdM - 0.5) / 14.0);
        double vertPenalty = Math.Exp(-Math.Max(0.0, vertStdM - 0.3) / 12.0);
        return Math.Clamp(baseConf * posPenalty * vertPenalty, 0.05, 0.98);
    }

    private void BuildUnavailableDiagnostics(
        IReadOnlyList<SensorSample> input, IReadOnlyList<string> rejected, IReadOnlyList<string> faulted, DateTime nowUtc, string reason)
    {
        var cov = BuildCovarianceSummary();
        var obs = new LocalizationAxisObservability(
            AxisObservabilityStatus.Unobservable, AxisObservabilityStatus.Unobservable, AxisObservabilityStatus.Unobservable,
            AxisObservabilityStatus.Unobservable, AxisObservabilityStatus.Unobservable, AxisObservabilityStatus.Unobservable,
            AxisObservabilityStatus.Unobservable, AxisObservabilityStatus.Unobservable, AxisObservabilityStatus.Unobservable,
            new[] { "PositionX", "PositionY", "PositionZ", "VelocityX", "VelocityY", "VelocityZ", "Roll", "Pitch", "Yaw" },
            reason);

        _lastHealthSnapshot = new LocalizationHealthSnapshot(
            _lastVehicleId, Name, nowUtc, LocalizationHealthMode.UnobservableLost, false, 0.0, 0.0, false,
            obs, cov, Array.Empty<string>(), faulted, reason);

        LastDiagnostics = new FusionDiagnostics(
            Name, nowUtc, input.Count, 0, rejected.Count, Array.Empty<string>(), rejected, 0.0, false, reason).Sanitized();
    }

    private void ResetCovariance(double posVar, double velVar, double attVar, double accBiasVar, double gyroBiasVar)
    {
        _p = new double[Dim, Dim];
        for (int i = 0; i < 3; i++)
        {
            _p[i, i] = posVar;
            _p[3 + i, 3 + i] = velVar;
            _p[6 + i, 6 + i] = attVar;
            _p[9 + i, 9 + i] = accBiasVar;
            _p[12 + i, 12 + i] = gyroBiasVar;
        }
    }

    private static double[,] RotationMatrix(double r, double p, double y)
    {
        double cr = Math.Cos(r), sr = Math.Sin(r);
        double cp = Math.Cos(p), sp = Math.Sin(p);
        double cy = Math.Cos(y), sy = Math.Sin(y);
        return new[,]
        {
            { cy * cp, cy * sp * sr - sy * cr, cy * sp * cr + sy * sr },
            { sy * cp, sy * sp * sr + cy * cr, sy * sp * cr - cy * sr },
            { -sp,     cp * sr,                cp * cr }
        };
    }

    private static Vec3 RotateBodyToWorld(Vec3 v, double r, double p, double y)
    {
        var m = RotationMatrix(r, p, y);
        return new Vec3(
            m[0, 0] * v.X + m[0, 1] * v.Y + m[0, 2] * v.Z,
            m[1, 0] * v.X + m[1, 1] * v.Y + m[1, 2] * v.Z,
            m[2, 0] * v.X + m[2, 1] * v.Y + m[2, 2] * v.Z);
    }

    private static double WrapRad(double a)
    {
        while (a > Math.PI) a -= 2.0 * Math.PI;
        while (a < -Math.PI) a += 2.0 * Math.PI;
        return a;
    }

    private static double[,] Identity(int n)
    {
        var m = new double[n, n];
        for (int i = 0; i < n; i++) m[i, i] = 1.0;
        return m;
    }

    private static double[,] Multiply(double[,] a, double[,] b)
    {
        int n = a.GetLength(0);
        var c = new double[n, n];
        for (int i = 0; i < n; i++)
            for (int k = 0; k < n; k++)
            {
                double aik = a[i, k];
                if (aik == 0.0) continue;
                for (int j = 0; j < n; j++)
                    c[i, j] += aik * b[k, j];
            }
        return c;
    }

    private static double[,] MultiplyTransposeB(double[,] a, double[,] b)
    {
        int n = a.GetLength(0);
        var c = new double[n, n];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                double sum = 0.0;
                for (int k = 0; k < n; k++)
                    sum += a[i, k] * b[j, k];
                c[i, j] = sum;
            }
        return c;
    }

    private static void EnforceSymmetryAndFloor(double[,] m)
    {
        int n = m.GetLength(0);
        for (int i = 0; i < n; i++)
        {
            if (!double.IsFinite(m[i, i]) || m[i, i] < 1e-9) m[i, i] = 1e-9;
            for (int j = i + 1; j < n; j++)
            {
                double avg = 0.5 * (m[i, j] + m[j, i]);
                if (!double.IsFinite(avg)) avg = 0.0;
                m[i, j] = avg;
                m[j, i] = avg;
            }
        }
    }
}
