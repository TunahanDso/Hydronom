using System;
using System.Collections.Generic;
using Hydronom.Core.Domain;
using Hydronom.Core.World.Models;

namespace Hydronom.Core.Control
{
    /// <summary>
    /// What the vehicle needs to turn, from its profile or its learned model: mass, inertia, drag and turning moment. The controller turns with
    /// <see cref="MomentNm"/>, and the decision predicts the same turn before it relies on it.
    /// </summary>
    /// <param name="SurgeNPerYawNm">Forward force that every Nm costs. 0 with reverse or steered thrust.</param>
    public sealed record TurnModel(double MassKg, double YawInertiaKgM2, double YawAuthorityNm, double SurgeNPerYawNm,
        double SurgeDragLinear, double SurgeDragQuadratic, double SwayDragLinear, double SwayDragQuadratic, double YawDragLinear, double YawDragQuadratic)
    {
        /// <summary>
        /// How quickly a heading error is closed, rad/s. In the water the drag damps the turn as well. Without it only the moment does, and the safety
        /// limiter lets that change by 15 Nm/s: a quicker response makes a heavy vehicle on wheels swing.
        /// </summary>
        private const double InWaterRadS = 4.0, WithoutDragRadS = 2.0;
        private const double FullMomentErrorRad = 0.11;
        private const double StepS = 0.05, HorizonS = 12.0;

        /// <summary>The turn is only predicted when all of it is known. A vehicle on wheels has other forces than drag.</summary>
        public bool IsKnown => MassKg > 0 && YawInertiaKgM2 > 0 && YawAuthorityNm > 0 && SurgeDragLinear > 0 && SwayDragLinear > 0 && YawDragLinear > 0;

        /// <summary>
        /// Critically damped turn, scaled by the inertia of the vehicle and limited by the moment that it really has. The drag of the wanted turn
        /// rate is added, otherwise the water damps the turn a second time and a vehicle with much drag only creeps to its heading.
        /// </summary>
        public static double MomentNm(double headingErrorRad, double yawRateRadS, double inertiaKgM2, double authorityNm, double dragLinear = 0.0, double dragQuadratic = 0.0)
        {
            // A heavy hull with the same response would ask for all of its moment at two degrees of error, and swing between both ends of it while the drives follow.
            // The full moment belongs to an error of about 6 degrees. A light boat has enough moment for the quicker response.
            double response = dragLinear > 0.0 ? inertiaKgM2 > 0.0 ? Math.Min(InWaterRadS, Math.Sqrt(authorityNm / (FullMomentErrorRad * inertiaKgM2))) : InWaterRadS : WithoutDragRadS;
            double wantedRate = 0.5 * response * headingErrorRad;
            return Math.Clamp(2.0 * response * inertiaKgM2 * (wantedRate - yawRateRadS) + (dragLinear + dragQuadratic * Math.Abs(wantedRate)) * wantedRate,
                -authorityNm, authorityNm);
        }

        /// <summary>
        /// Drives the vehicle on toward a point with its present speed and turn rate, and gives the least distance between the hull and an obstacle
        /// that it comes nearer to. A vehicle without reverse thrust turns only while it pushes, so slowing down first can cost more way than
        /// turning at once. Null when the turn cannot be predicted.
        /// </summary>
        public double? PredictedClearanceM(VehicleState state, Vec3 point, double speedMps, double hullRadiusM,
            IReadOnlyList<HydronomWorldObject> objects, DateTime nowUtc) => Predict(state, point, speedMps, hullRadiusM, 0.5, objects, nowUtc)?.ClearanceM;

        /// <summary>The whole prediction: the least distance on the way, whether the point is reached within the tolerance, and the state at the end.</summary>
        public TurnPrediction? Predict(VehicleState state, Vec3 point, double speedMps, double hullRadiusM, double toleranceM,
            IReadOnlyList<HydronomWorldObject> objects, DateTime nowUtc)
        {
            ArgumentNullException.ThrowIfNull(objects);
            if (!IsKnown) return null;
            var body = state.Orientation.WorldToBody(state.LinearVelocity);
            double x = state.Position.X, y = state.Position.Y, yaw = state.Orientation.YawDeg * Math.PI / 180.0, rate = state.AngularVelocity.Z * Math.PI / 180.0;
            double u = body.X, v = body.Y, nearest = double.PositiveInfinity, least = double.PositiveInfinity;
            bool reached = false;
            if (!double.IsFinite(x + y + yaw + rate + u + v + speedMps)) return null;
            for (double t = 0.0; t <= HorizonS; t += StepS)
            {
                var at = nowUtc.AddSeconds(t);
                foreach (var o in objects)
                {
                    if (!o.BlocksWay || o.FootprintRadiusM <= 0.01) continue;
                    var (ox, oy) = o.PositionAt(at);
                    double free = Math.Sqrt((ox - x) * (ox - x) + (oy - y) * (oy - y)) - o.FootprintRadiusM - hullRadiusM;
                    // Leaving an obstacle that is near is allowed, coming nearer is not.
                    if (free < least && (ox - x) * (u * Math.Cos(yaw) - v * Math.Sin(yaw) - o.VelocityX) + (oy - y) * (u * Math.Sin(yaw) + v * Math.Cos(yaw) - o.VelocityY) > 0) least = free;
                }
                double left = Math.Sqrt((point.X - x) * (point.X - x) + (point.Y - y) * (point.Y - y));
                // Past the point the route turns again. That corner is planned with its own margin.
                reached = left <= toleranceM;
                if (reached || (left > nearest + 0.2 && nearest < 1.5)) break;
                nearest = Math.Min(nearest, left);
                double error = Math.IEEERemainder(Math.Atan2(point.Y - y, point.X - x) - yaw, 2.0 * Math.PI);
                double moment = MomentNm(error, rate, YawInertiaKgM2, YawAuthorityNm, YawDragLinear, YawDragQuadratic);
                double push = Math.Max(Math.Abs(moment) * SurgeNPerYawNm, u < speedMps ? SurgeDragLinear * speedMps + SurgeDragQuadratic * speedMps * speedMps : 0.0);
                double du = (push - SurgeDragLinear * u - SurgeDragQuadratic * u * Math.Abs(u)) / MassKg + v * rate;
                double dv = -(SwayDragLinear * v + SwayDragQuadratic * v * Math.Abs(v)) / MassKg - u * rate;
                rate += (moment - YawDragLinear * rate - YawDragQuadratic * rate * Math.Abs(rate)) / YawInertiaKgM2 * StepS;
                u += du * StepS;
                v += dv * StepS;
                yaw += rate * StepS;
                x += (u * Math.Cos(yaw) - v * Math.Sin(yaw)) * StepS;
                y += (u * Math.Sin(yaw) + v * Math.Cos(yaw)) * StepS;
            }
            return new(least, reached, state with
            {
                Position = new Vec3(x, y, state.Position.Z),
                Orientation = new Orientation(state.Orientation.RollDeg, state.Orientation.PitchDeg, Math.IEEERemainder(yaw * 180.0 / Math.PI, 360.0)),
                LinearVelocity = new Vec3(u * Math.Cos(yaw) - v * Math.Sin(yaw), u * Math.Sin(yaw) + v * Math.Cos(yaw), 0),
                AngularVelocity = new Vec3(0, 0, rate * 180.0 / Math.PI)
            });
        }
    }

    /// <param name="ClearanceM">Least distance between the hull and an obstacle that it comes nearer to. Infinite when there is none.</param>
    public sealed record TurnPrediction(double ClearanceM, bool Reached, VehicleState End);
}
