using System;
using System.Collections.Generic;
using Hydronom.Core.Domain;
using Hydronom.Core.World.Models;

namespace Hydronom.Core.Planning.Planners
{
    /// <summary>
    /// Way that the vehicle has left before its present course brings the hull to an obstacle. A route around needs time to turn; until then the
    /// speed must allow a stop. The rule looks only at motion, so it also covers an obstacle that appears late or comes nearer by itself.
    /// </summary>
    public static class ObstacleStopRule
    {
        /// <summary>Distance that stays free. Less than the smallest margin of a route, so following a route never brakes the vehicle.</summary>
        public const double ReserveM = 0.3;
        private const double MinSpeedMps = 0.1, HorizonS = 10.0;

        /// <returns>Null when the present course is free.</returns>
        public static double? DistanceToContactM(VehicleState state, double hullRadiusM, IEnumerable<HydronomWorldObject> objects, DateTime nowUtc)
        {
            ArgumentNullException.ThrowIfNull(objects);
            double vx = state.LinearVelocity.X, vy = state.LinearVelocity.Y, speed = Math.Sqrt(vx * vx + vy * vy);
            if (!double.IsFinite(speed) || speed < MinSpeedMps) return null;
            double? nearest = null;
            foreach (var o in objects)
            {
                if (!o.BlocksWay || o.FootprintRadiusM <= 0.01) continue;
                var (x, y) = o.PositionAt(nowUtc);
                double rx = x - state.Position.X, ry = y - state.Position.Y, wx = vx - o.VelocityX, wy = vy - o.VelocityY;
                double closing = rx * wx + ry * wy, relative = wx * wx + wy * wy, radius = o.FootprintRadiusM + hullRadiusM + ReserveM;
                // The vehicle itself must move toward the obstacle. Braking does not help against one that comes from behind.
                if (closing <= 0.0 || relative < 1e-6 || rx * vx + ry * vy <= 0.0) continue;
                double c = rx * rx + ry * ry - radius * radius, discriminant = closing * closing - relative * c;
                if (discriminant < 0.0) continue;
                double seconds = c <= 0.0 ? 0.0 : (closing - Math.Sqrt(discriminant)) / relative;
                if (seconds > HorizonS) continue;
                nearest = Math.Min(nearest ?? double.PositiveInfinity, speed * seconds);
            }
            return nearest;
        }
    }
}
