using System;
using Hydronom.Core.Domain;

namespace Hydronom.Core.Control;

/// <summary>
/// Heading that leads back to the line between two points of a way. Who steers for the far end alone keeps to the line only as well as the compass is:
/// two degrees are three meters after a hundred, and the vehicle sees in its own position that it is beside the line.
/// </summary>
public static class LineKeeping
{
    /// <param name="aheadM">Distance along the line to the place that is steered for. A compass error of two degrees leaves a thirtieth of it as distance from the line.</param>
    /// <returns>Null where the line has no direction or the vehicle is at its end.</returns>
    public static double? HeadingDeg(Vec3 from, Vec3 to, Vec3 at, double aheadM)
    {
        double dx = to.X - from.X, dy = to.Y - from.Y, length = Math.Sqrt(dx * dx + dy * dy);
        if (!(length > 0.5) || !(aheadM > 0)) return null;
        double along = ((at.X - from.X) * dx + (at.Y - from.Y) * dy) / length, u = Math.Min(length, Math.Max(0, along) + aheadM) / length;
        double x = from.X + u * dx - at.X, y = from.Y + u * dy - at.Y;
        return x * x + y * y < 0.25 ? null : Math.Atan2(y, x) * 180 / Math.PI;
    }
}
