using System;
using System.Collections.Generic;
using Hydronom.Core.Domain;

namespace Hydronom.Core.Perception.Localization;

/// <summary>
/// Explicit per-axis observability classification so consumers (Runtime, Planning, P12 Ops)
/// always know which state axes are directly constrained vs drifting unobservably.
/// </summary>
public enum AxisObservabilityStatus
{
    Unobservable = 0,
    WeaklyObservable = 1,
    IndirectlyObservable = 2,
    Observable = 3
}

/// <summary>
/// High-level localization health regime reported alongside every estimate.
/// </summary>
public enum LocalizationHealthMode
{
    NominalGnss = 0,
    AidedDeadReckoning = 1,
    ZeroVelocityConstrained = 2,
    InertialOnlyDegrading = 3,
    ReacquiringGnss = 4,
    UnobservableLost = 5
}

public sealed record LocalizationAxisObservability(
    AxisObservabilityStatus PositionX,
    AxisObservabilityStatus PositionY,
    AxisObservabilityStatus PositionZ,
    AxisObservabilityStatus VelocityX,
    AxisObservabilityStatus VelocityY,
    AxisObservabilityStatus VelocityZ,
    AxisObservabilityStatus Roll,
    AxisObservabilityStatus Pitch,
    AxisObservabilityStatus Yaw,
    IReadOnlyList<string> UnobservableAxes,
    string ReasonSummary)
{
    public bool HorizontalPositionObservable =>
        PositionX >= AxisObservabilityStatus.IndirectlyObservable &&
        PositionY >= AxisObservabilityStatus.IndirectlyObservable;

    public bool VerticalPositionObservable =>
        PositionZ >= AxisObservabilityStatus.IndirectlyObservable;
}

public sealed record LocalizationCovarianceSummary(
    double PositionStdXM,
    double PositionStdYM,
    double PositionStdZM,
    double VelocityStdXMps,
    double VelocityStdYMps,
    double VelocityStdZMps,
    double RollStdDeg,
    double PitchStdDeg,
    double YawStdDeg,
    double PositionTraceM2,
    double? NormalizedEstimationErrorSq = null)
{
    public double HorizontalPositionStdM => Math.Sqrt(PositionStdXM * PositionStdXM + PositionStdYM * PositionStdYM);
}

/// <summary>
/// Complete runtime-consumable localization health, uncertainty, and observability report.
/// Consumable by Hydronom.Runtime, P11 cooperative fleet logic, and Claude P12 Operation Confluence.
/// </summary>
public sealed record LocalizationHealthSnapshot(
    string VehicleId,
    string EstimatorName,
    DateTime TimestampUtc,
    LocalizationHealthMode HealthMode,
    bool EstimateAvailable,
    double Confidence01,
    double GnssOutageDurationSeconds,
    bool IsReacquiringGnss,
    LocalizationAxisObservability Observability,
    LocalizationCovarianceSummary Covariance,
    IReadOnlyList<string> ActiveAidingSensors,
    IReadOnlyList<string> FaultedOrRejectedSensors,
    string DiagnosticsSummary);

/// <summary>
/// Extensible body-frame visual odometry incremental measurement contract.
/// Decoupled from rendering engines (Claude's Rust/wgpu or external vision nodes).
/// </summary>
public sealed record VisualOdometryDelta(
    string SensorId,
    DateTime FromTimestampUtc,
    DateTime ToTimestampUtc,
    Vec3 DeltaPositionBodyM,
    double DeltaYawRad,
    double PositionStdM,
    double YawStdRad,
    int TrackedFeatureInliers,
    bool Valid,
    string QualityReason = "OK")
{
    public bool IsFinite =>
        double.IsFinite(DeltaPositionBodyM.X) &&
        double.IsFinite(DeltaPositionBodyM.Y) &&
        double.IsFinite(DeltaPositionBodyM.Z) &&
        double.IsFinite(DeltaYawRad) &&
        double.IsFinite(PositionStdM) && PositionStdM > 0.0 &&
        double.IsFinite(YawStdRad) && YawStdRad > 0.0;
}

/// <summary>
/// Pluggable visual odometry adapter interface for GNSS-denied localization (Section 3 &amp; 8).
/// </summary>
public interface IVisualOdometryAdapter
{
    string AdapterName { get; }
    bool IsReady { get; }
    bool TryConsumeLatestDelta(DateTime currentUtc, out VisualOdometryDelta? delta);
}
