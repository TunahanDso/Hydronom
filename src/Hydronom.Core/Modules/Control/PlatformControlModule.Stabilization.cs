using Hydronom.Core.Control;
using Hydronom.Core.Domain;

namespace Hydronom.Core.Modules.Control
{
    public sealed partial class PlatformControlModule
    {
        private readonly record struct SecondaryControlAxes(
            double Fy,
            double Fz,
            double Tx,
            double Ty
        );

        private double _depthIntegralN;
        private const double DepthIntegralKiNPerMSec = 12.0;
        private const double MaxDepthIntegralN = 45.0;
        private const double WaterIntegralKiNPerMSec = 3.0;
        // Rotors also turn the vehicle level. In the air they never go below this share of the hover lift, not even to sink faster.
        private const double MinAirborneLiftShare = 0.3;
        private const double GroundHeightM = 0.10;

        /// <summary>
        /// Height control of a vehicle that hangs on its rotors. Air damps it hardly at all, so the damping comes from its own mass (critical).
        /// The climb and sink speeds stay below what it can brake with half of its spare force: gravity when climbing, spare thrust when sinking.
        /// </summary>
        private static double AerialHeightForceN(double heightErrorM, double climbMps, double hoverN, double maxLiftN, double massScale)
        {
            double massKg = hoverN / AerialFlightPhysics.StandardGravityMps2;
            double stiffness = DepthKp * MaxFzN * massScale, damping = 2.0 * Math.Sqrt(stiffness * massKg), rate = stiffness / damping;
            double maxClimb = 0.5 * AerialFlightPhysics.StandardGravityMps2 / rate;
            double maxSink = 0.5 * Math.Max(0.0, maxLiftN - hoverN) / massKg / rate;
            return damping * (Math.Clamp(rate * heightErrorM, -maxSink, maxClimb) - climbMps);
        }

        private SecondaryControlAxes StabilizeSecondaryAxes(
            ControlIntent intent,
            VehicleState state,
            double dt)
        {
            var velocityBody = state.Orientation.WorldToBody(state.LinearVelocity);

            var fy = -Safe(velocityBody.Y) * 2.0;

            var tx =
                ((-state.Orientation.RollDeg) * RollKp -
                 Safe(state.AngularVelocity.X) * RollKd) *
                MaxTxNm;

            var ty =
                ((-state.Orientation.PitchDeg) * PitchKp -
                 Safe(state.AngularVelocity.Y) * PitchKd) *
                MaxTyNm;

            var fz = 0.0;
            bool hasHoverTrim = double.IsFinite(DynamicsModel.HoverGravityTrimN) && DynamicsModel.HoverGravityTrimN > 0.0;
            // Reserve 6% collective rotor headroom when profile heave ceiling is known so collective lift
            // never saturates pitch/roll attitude stabilization on multirotors/VTOLs.
            double maxPosFz = hasHoverTrim
                ? (DynamicsModel.MaxPositiveHeaveN > 1.0
                    ? Math.Min(DynamicsModel.MaxPositiveHeaveN * 0.94, DynamicsModel.HoverGravityTrimN + MaxFzN + MaxDepthIntegralN)
                    : Math.Min(400.0, DynamicsModel.HoverGravityTrimN + MaxFzN + MaxDepthIntegralN))
                : MaxFzN;

            double minFz = -MaxFzN;
            if (intent.HoldDepth)
            {
                var depthError = intent.DesiredDepthMeters - state.Position.Z;
                var verticalVelocity = Safe(velocityBody.Z);
                var dyn = DynamicsModel;
                double massScale = dyn.Enabled ? dyn.MassRatio : 1.0;
                double heaveDragFf = dyn.Enabled
                    ? dyn.LinearDragZ * Math.Clamp(depthError * 0.6, -1.5, 1.5) * 0.35
                    : 0.0;
                double lift = 0.0;
                double hoverTrim = hasHoverTrim ? dyn.HoverGravityTrimN : 0.0;

                // Standard aerospace bounded anti-windup altitude integral trim for aerial lift vehicles:
                // allows nominal Disabled/Shadow/Fixed flight controllers to trim unknown payload weight
                // perturbations without relying on ADT, while Active learned mass starts near-trimmed at tick 0.
                double integralTrim = 0.0;
                bool liftSaturated = false;
                if (hasHoverTrim)
                {
                    lift = AerialHeightForceN(depthError, Safe(state.LinearVelocity.Z), hoverTrim, maxPosFz, massScale);
                    minFz = state.Position.Z > GroundZ + GroundHeightM ? MinAirborneLiftShare * hoverTrim : 0.0;
                    // At a thrust limit, as on the ground at take-off, more integral only adds overshoot later.
                    double wanted = hoverTrim + _depthIntegralN + lift;
                    liftSaturated = depthError > 0.0 ? wanted >= maxPosFz : wanted <= minFz;
                    if (intent.DesiredDepthMeters <= GroundZ + 0.05 && state.Position.Z <= GroundZ + 0.10)
                    {
                        _depthIntegralN *= 0.85;
                    }
                    else if (depthError * _depthIntegralN < -0.5)
                    {
                        // Fast anti-windup discharge when commanded vertical direction reverses (e.g. climb -> descent)
                        _depthIntegralN = Math.Clamp(
                            _depthIntegralN + depthError * DepthIntegralKiNPerMSec * 1.5 * dt,
                            -MaxDepthIntegralN,
                            MaxDepthIntegralN);
                    }
                    else if (Math.Abs(verticalVelocity) < 0.25 && Math.Abs(depthError) > 0.10 && !liftSaturated)
                    {
                        // Conditional anti-windup: integrate only genuine steady-state gravity sag (|vz| < 0.25 m/s),
                        // never winding up during active climb/descent motion.
                        _depthIntegralN = Math.Clamp(
                            _depthIntegralN + depthError * DepthIntegralKiNPerMSec * dt,
                            -MaxDepthIntegralN,
                            MaxDepthIntegralN);
                    }
                    integralTrim = _depthIntegralN;
                }
                else
                {
                    // In the water the hull carries nearly all of the weight. The rest is known from the profile, and what it does not know shows as a steady error.
                    _depthIntegralN = dyn.WeightInWaterN is not { } weight || state.Position.Z > -GroundHeightM ? 0.0
                        : Math.Abs(verticalVelocity) < 0.1 && Math.Abs(depthError) < 0.6 ? Math.Clamp(_depthIntegralN + depthError * WaterIntegralKiNPerMSec * dt, -0.3 * MaxFzN, 0.3 * MaxFzN) : _depthIntegralN;
                    integralTrim = (dyn.WeightInWaterN ?? 0.0) + _depthIntegralN;
                }

                fz = hoverTrim + integralTrim + heaveDragFf + (hasHoverTrim ? lift :
                    (depthError * DepthKp - verticalVelocity * DepthKd) * MaxFzN * massScale);
            }
            else
            {
                _depthIntegralN = 0.0;
            }

            return new SecondaryControlAxes(
                Fy: Math.Clamp(fy, -MaxFyN, MaxFyN),
                Fz: Math.Clamp(fz, Math.Min(minFz, maxPosFz), maxPosFz),
                Tx: Math.Clamp(tx, -MaxTxNm, MaxTxNm),
                Ty: Math.Clamp(ty, -MaxTyNm, MaxTyNm)
            );
        }
    }
}