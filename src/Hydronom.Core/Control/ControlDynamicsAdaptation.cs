using System;

namespace Hydronom.Core.Control;

/// <summary>
/// Platform-independent dynamics parameters passed from the active Digital Twin / nominal profile
/// to <see cref="Modules.Control.PlatformControlModule"/> for physics-based feedforward and
/// inertia-scaled feedback damping. When <see cref="Enabled"/> is false, the controller uses
/// legacy constant gains (preserving Shadow / Disabled zero-impact invariants).
/// </summary>
public sealed record ControlDynamicsAdaptation(
    bool Enabled,
    double MassKg,
    double NominalMassKg,
    double InertiaZ,
    double NominalInertiaZ,
    double LinearDragX,
    double QuadraticDragX,
    double LinearDragZ,
    double QuadraticDragZ,
    double AngularLinearDragZ,
    double AngularQuadraticDragZ,
    double RudderYawEffectivenessScale = 1.0,
    double HoverGravityTrimN = 0.0,
    double MaxPositiveHeaveN = 0.0)
{
    /// <summary>Forward drag in the air, N per m/s. Without reverse thrust it is all that slows a flying vehicle. 0 = unknown.</summary>
    public double AirSurgeDragNPerMps { get; init; }
    /// <summary>Forward speed that the safety limits of a flying vehicle allow. 0 = use the general ceiling of the controller.</summary>
    public double CruiseCeilingMps { get; init; }
    /// <summary>Forward force that the control may ask for, when the host allows more than the general bound. 0 = general bound.</summary>
    public double SurgeForceLimitN { get; init; }
    /// <summary>Mass that the vehicle must brake, from its profile in every twin mode. 0 = unknown.</summary>
    public double SurgeMassKg { get; init; }
    /// <summary>Drag of the profile, N per m/s and N per (m/s)². It is all that slows a vehicle without reverse thrust. 0 = unknown.</summary>
    public double SurgeDragLinear { get; init; }
    public double SurgeDragQuadratic { get; init; }
    /// <summary>Yaw inertia that the vehicle must stop, from its profile in every twin mode. 0 = unknown.</summary>
    public double YawInertiaKgM2 { get; init; }
    /// <summary>Drag of a turn in the water, Nm per rad/s and Nm per (rad/s)², from the profile in every twin mode. 0 = unknown.</summary>
    public double YawDragLinear { get; init; }
    public double YawDragQuadratic { get; init; }
    /// <summary>Yaw inertia of a flying vehicle: the air hardly damps its turn. 0 = unknown.</summary>
    public double AirYawInertiaKgM2 { get; init; }
    /// <summary>Weight less buoyancy of a submerged vehicle by its profile. Negative when it floats up. Null when its volume is unknown.</summary>
    public double? WeightInWaterN { get; init; }
    /// <summary>Force that the tyres of a wheeled vehicle can pass to the ground, as far as it is known beforehand. 0 = no wheels.</summary>
    public double WheelGripN { get; init; }
    public double WheelHalfBaseM { get; init; }
    public double WheelHalfTrackM { get; init; }

    public static ControlDynamicsAdaptation Disabled { get; } = new(
        Enabled: false,
        MassKg: 1.0,
        NominalMassKg: 1.0,
        InertiaZ: 1.0,
        NominalInertiaZ: 1.0,
        LinearDragX: 0.0,
        QuadraticDragX: 0.0,
        LinearDragZ: 0.0,
        QuadraticDragZ: 0.0,
        AngularLinearDragZ: 0.0,
        AngularQuadraticDragZ: 0.0,
        RudderYawEffectivenessScale: 1.0,
        HoverGravityTrimN: 0.0,
        MaxPositiveHeaveN: 0.0);

    public ControlDynamicsAdaptation Sanitized()
    {
        static double Pos(double v, double fb) => double.IsFinite(v) && v > 1e-6 ? v : fb;
        static double NonNeg(double v) => double.IsFinite(v) && v >= 0.0 ? v : 0.0;
        static double? Known(double? v) => v is { } x && double.IsFinite(x) ? x : null;

        if (!Enabled)
            return Disabled with
            {
                HoverGravityTrimN = NonNeg(HoverGravityTrimN),
                MaxPositiveHeaveN = NonNeg(MaxPositiveHeaveN),
                AirSurgeDragNPerMps = NonNeg(AirSurgeDragNPerMps),
                CruiseCeilingMps = NonNeg(CruiseCeilingMps),
                SurgeForceLimitN = NonNeg(SurgeForceLimitN),
                AirYawInertiaKgM2 = NonNeg(AirYawInertiaKgM2),
                SurgeMassKg = NonNeg(SurgeMassKg),
                SurgeDragLinear = NonNeg(SurgeDragLinear),
                SurgeDragQuadratic = NonNeg(SurgeDragQuadratic),
                YawInertiaKgM2 = NonNeg(YawInertiaKgM2),
                YawDragLinear = NonNeg(YawDragLinear),
                YawDragQuadratic = NonNeg(YawDragQuadratic),
                WeightInWaterN = Known(WeightInWaterN), WheelGripN = NonNeg(WheelGripN), WheelHalfBaseM = NonNeg(WheelHalfBaseM), WheelHalfTrackM = NonNeg(WheelHalfTrackM)
            };

        return new ControlDynamicsAdaptation(
            Enabled: true,
            MassKg: Pos(MassKg, 1.0),
            NominalMassKg: Pos(NominalMassKg, 1.0),
            InertiaZ: Pos(InertiaZ, 1.0),
            NominalInertiaZ: Pos(NominalInertiaZ, 1.0),
            LinearDragX: NonNeg(LinearDragX),
            QuadraticDragX: NonNeg(QuadraticDragX),
            LinearDragZ: NonNeg(LinearDragZ),
            QuadraticDragZ: NonNeg(QuadraticDragZ),
            AngularLinearDragZ: NonNeg(AngularLinearDragZ),
            AngularQuadraticDragZ: NonNeg(AngularQuadraticDragZ),
            RudderYawEffectivenessScale: Math.Clamp(Pos(RudderYawEffectivenessScale, 1.0), 0.25, 3.0),
            HoverGravityTrimN: NonNeg(HoverGravityTrimN),
            MaxPositiveHeaveN: NonNeg(MaxPositiveHeaveN))
        {
            AirSurgeDragNPerMps = NonNeg(AirSurgeDragNPerMps),
            CruiseCeilingMps = NonNeg(CruiseCeilingMps), SurgeForceLimitN = NonNeg(SurgeForceLimitN),
            AirYawInertiaKgM2 = NonNeg(AirYawInertiaKgM2),
            SurgeMassKg = NonNeg(SurgeMassKg),
            SurgeDragLinear = NonNeg(SurgeDragLinear),
            SurgeDragQuadratic = NonNeg(SurgeDragQuadratic),
            YawInertiaKgM2 = NonNeg(YawInertiaKgM2),
            YawDragLinear = NonNeg(YawDragLinear),
            YawDragQuadratic = NonNeg(YawDragQuadratic),
            WeightInWaterN = Known(WeightInWaterN), WheelGripN = NonNeg(WheelGripN), WheelHalfBaseM = NonNeg(WheelHalfBaseM), WheelHalfTrackM = NonNeg(WheelHalfTrackM)
        };
    }

    public double MassRatio =>
        Enabled ? Math.Clamp(MassKg / Math.Max(1e-6, NominalMassKg), 0.40, 2.50) : 1.0;

    public double InertiaZRatio =>
        Enabled ? Math.Clamp(InertiaZ / Math.Max(1e-6, NominalInertiaZ), 0.40, 2.50) : 1.0;
}
