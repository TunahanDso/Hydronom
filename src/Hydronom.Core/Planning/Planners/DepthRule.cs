using System;
using Hydronom.Core.Domain;

namespace Hydronom.Core.Planning.Planners
{
    /// <summary>What a hull that needs water below it must not do to keep clear of something else.</summary>
    public static class DepthRule
    {
        /// <summary>
        /// The direction out of the safety distance of an obstacle for a hull that needs water: the one that leads most directly away among those that keep it afloat.
        /// Null when every direction away is a bank. Then it is better to stay than to run aground in front of something that stands still.
        /// </summary>
        public static (double X, double Y)? AwayOverWater(Vec3 at, double awayX, double awayY, double hullM, Func<double, double, double> waterBelowM)
        {
            double Water(double x, double y)
            {
                double least = double.PositiveInfinity, heading = Math.Atan2(y, x);
                foreach (double off in (double[])[-0.6, 0, 0.6])
                    least = Math.Min(least, waterBelowM(at.X + (hullM + 1.0) * Math.Cos(heading + off), at.Y + (hullM + 1.0) * Math.Sin(heading + off)));
                return least;
            }
            const double enough = 0.5;
            if (Water(awayX, awayY) >= enough) return (awayX, awayY);
            (double X, double Y)? best = null;
            double most = -0.1;
            for (int k = 0; k < 24; k++)
            {
                double x = Math.Cos(k * Math.PI / 12), y = Math.Sin(k * Math.PI / 12), along = x * awayX + y * awayY;
                if (along > most && Water(x, y) >= enough) (best, most) = ((x, y), along);
            }
            return best;
        }
    }
}
