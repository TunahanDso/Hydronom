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

        /// <summary>Highest speed from which drag alone stops the vehicle within the way. Infinite when the drag is unknown.</summary>
        public static double CoastingSpeedMps(double wayM, double massKg, double dragLinear, double dragQuadratic)
        {
            if (massKg <= 0.0 || dragLinear <= 0.0) return double.PositiveInfinity;
            return dragQuadratic <= 1e-6 ? wayM * dragLinear / massKg
                : dragLinear / dragQuadratic * (Math.Exp(Math.Min(20.0, wayM * dragQuadratic / massKg)) - 1.0);
        }

        /// <summary>Way that a straight course leaves free now, for a vehicle that chooses between two courses. Infinite when nothing is on it.</summary>
        public static double FreeWayM(Vec3 from, double courseDeg, double hullRadiusM, IEnumerable<HydronomWorldObject> objects, DateTime nowUtc)
        {
            ArgumentNullException.ThrowIfNull(objects);
            double cx = Math.Cos(courseDeg * Math.PI / 180.0), cy = Math.Sin(courseDeg * Math.PI / 180.0), free = double.PositiveInfinity;
            foreach (var o in objects)
            {
                if (!o.BlocksWay || o.FootprintRadiusM <= 0.01) continue;
                var (x, y) = o.PositionAt(nowUtc);
                double rx = x - from.X, ry = y - from.Y, along = rx * cx + ry * cy, radius = o.FootprintRadiusM + hullRadiusM + ReserveM;
                double chord = radius * radius - (rx * rx + ry * ry - along * along);
                if (along > 0.0 && chord > 0.0) free = Math.Min(free, Math.Max(0.0, along - Math.Sqrt(chord)));
            }
            return free;
        }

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
