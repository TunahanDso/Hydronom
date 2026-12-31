using Hydronom.Core.Fusion.Diagnostics;
using Hydronom.Core.Fusion.Estimation;
using Hydronom.Core.Fusion.Models;
using Hydronom.Core.Perception.Localization;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.State.Authority;

namespace Hydronom.Runtime.FusionRuntime;

public enum RuntimeLocalizationMode
{
    GnssImuBaseline = 0,
    InertialOnly = 1,
    PlatformAidedDeadReckoning = 2,
    HealthAndCovarianceSupervised = 3
}

/// <summary>
/// StateEstimator çağrılarını runtime loop içinde yöneten uygulama katmanı.
/// Runtime doğrudan estimator detaylarını bilmek zorunda kalmaz.
/// </summary>
public sealed class StateEstimatorRunner
{
    private readonly StateEstimator _estimator;

    public StateEstimatorRunner(StateEstimator estimator)
    {
        _estimator = estimator ?? throw new ArgumentNullException(nameof(estimator));
    }

    public static StateEstimatorRunner CreateForLocalizationMode(
        RuntimeLocalizationMode mode,
        GnssDeniedEskfOptions? eskfOptions = null,
        IVisualOdometryAdapter? visualOdometry = null) => mode switch
    {
        RuntimeLocalizationMode.GnssImuBaseline => new StateEstimatorRunner(new GpsImuStateEstimator()),
        RuntimeLocalizationMode.InertialOnly => new StateEstimatorRunner(new GnssDeniedErrorStateKalmanEstimator(
            (eskfOptions ?? new GnssDeniedEskfOptions()) with
            {
                EnableDvlAiding = false,
                EnableWheelOdometryAiding = false,
                EnableDepthOrBaroAiding = false,
                EnableZupt = false,
                EnableVisualOdometry = false,
                EnableHealthAndMahalanobisGating = false
            }, nameOverride: "runtime_inertial_only_eskf")),
        RuntimeLocalizationMode.PlatformAidedDeadReckoning => new StateEstimatorRunner(new GnssDeniedErrorStateKalmanEstimator(
            (eskfOptions ?? new GnssDeniedEskfOptions()) with
            {
                EnableHealthAndMahalanobisGating = false
            }, visualOdometry, nameOverride: "runtime_platform_aided_eskf")),
        _ => new StateEstimatorRunner(new GnssDeniedErrorStateKalmanEstimator(
            (eskfOptions ?? new GnssDeniedEskfOptions()) with
            {
                EnableHealthAndMahalanobisGating = true
            }, visualOdometry, nameOverride: "runtime_health_supervised_eskf"))
    };

    public string EstimatorName => _estimator.Name;

    public StateEstimator Estimator => _estimator;

    public FusionDiagnostics LastDiagnostics => _estimator.LastDiagnostics;

    public LocalizationHealthSnapshot? LastLocalizationHealth =>
        _estimator is GnssDeniedErrorStateKalmanEstimator eskf ? eskf.LastHealthSnapshot : null;

    public StateUpdateCandidate? Run(
        IReadOnlyList<SensorSample> samples,
        FusionContext context)
    {
        var candidate = _estimator.Estimate(samples, context);
        return candidate;
    }
}