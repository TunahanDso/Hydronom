using Hydronom.Core.Domain;

namespace Hydronom.Core.Control
{
    /// <summary>
    /// Decision katmanının controller'a verdiği hedef davranış modeli.
    ///
    /// Bu model:
    /// - araçtan bağımsızdır
    /// - fiziksel motor çıktısı içermez
    /// - operasyonel hedef taşır
    /// </summary>
    public sealed record ControlIntent(
        ControlIntentKind Kind,

        Vec3 TargetPosition,

        double TargetHeadingDeg,

        double DesiredForwardSpeedMps,

        double DesiredDepthMeters,

        double DesiredAltitudeMeters,

        bool HoldHeading,

        bool HoldDepth,

        bool AllowReverse,

        double RiskLevel,

        string Reason
    )
    {
        /// <summary>Way left in the plane to the next point where the vehicle must be slow: a sharp turn or the end. Null when there is none.</summary>
        public double? DistanceToStopM { get; init; }

        /// <summary>
        /// Prediction of the turn to the heading. True: it keeps clear of every obstacle, so the vehicle may push for it at its present speed.
        /// False: it would touch one, so a vehicle that turns only while it pushes must not push. Null: nothing is near, or it is not known.
        /// </summary>
        public bool? TurnKeepsClear { get; init; }

        /// <summary>The stern leads. Only for wheels, which roll back as easily as ahead.</summary>
        public bool Backwards { get; init; }

        public static ControlIntent Idle { get; } =
            new(
                Kind: ControlIntentKind.Idle,
                TargetPosition: Vec3.Zero,
                TargetHeadingDeg: 0.0,
                DesiredForwardSpeedMps: 0.0,
                DesiredDepthMeters: 0.0,
                DesiredAltitudeMeters: 0.0,
                HoldHeading: false,
                HoldDepth: false,
                AllowReverse: false,
                RiskLevel: 0.0,
                Reason: "IDLE");
    }
}