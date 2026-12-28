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
            double maxPosFz = hasHoverTrim
                ? Math.Min(400.0, DynamicsModel.HoverGravityTrimN + MaxFzN)
                : MaxFzN;

            if (intent.HoldDepth)
            {
                var depthError = intent.DesiredDepthMeters - state.Position.Z;
                var verticalVelocity = Safe(velocityBody.Z);
                var dyn = DynamicsModel;
                double massScale = dyn.Enabled ? dyn.MassRatio : 1.0;
                double heaveDragFf = dyn.Enabled
                    ? dyn.LinearDragZ * Math.Clamp(depthError * 0.6, -1.5, 1.5) * 0.35
                    : 0.0;
                double hoverTrim = hasHoverTrim ? dyn.HoverGravityTrimN : 0.0;

                fz = hoverTrim +
                    (depthError * DepthKp - verticalVelocity * DepthKd) *
                    MaxFzN * massScale + heaveDragFf;
            }

            return new SecondaryControlAxes(
                Fy: Math.Clamp(fy, -MaxFyN, MaxFyN),
                Fz: Math.Clamp(fz, -MaxFzN, maxPosFz),
                Tx: Math.Clamp(tx, -MaxTxNm, MaxTxNm),
                Ty: Math.Clamp(ty, -MaxTyNm, MaxTyNm)
            );
        }
    }
}