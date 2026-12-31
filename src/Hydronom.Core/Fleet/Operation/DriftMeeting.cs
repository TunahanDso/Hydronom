using Hydronom.Core.Domain;

namespace Hydronom.Core.Fleet.Operation;

/// <summary>
/// Where a boat waits for somebody whom the river carries. A kit changes hands only while its carrier lies still over ground. In a strong current a boat that drifts
/// along is too fast for that, however still it seems from the other boat. So it goes ahead, lies beside the line of the drift with its bow into the water, and lets
/// them come past.
/// </summary>
public static class DriftMeeting
{
    /// <summary>Slower than this it is enough to stay beside them.</summary>
    public const double FastMps = 0.3;
    /// <summary>Time to come to rest, and the time beside each other that a hand-over takes with something to spare.</summary>
    public const double SettleS = 8, BesideS = 13;

    /// <param name="at">Where they are now.</param>
    /// <param name="drift">Their motion over ground, m/s.</param>
    /// <param name="secondsTo">Time of the boat to a place, null where it cannot lie.</param>
    /// <param name="clearM">Nearest that the boat may come to their line.</param>
    /// <param name="reachM">Farthest at which something can be handed over.</param>
    public static Vec3? Place(Vec3 at, Vec3 drift, Func<double, double, double?> secondsTo, double clearM, double reachM, double farthestM = 160)
    {
        double speed = Math.Sqrt(drift.X * drift.X + drift.Y * drift.Y);
        if (speed < FastMps) return null;
        double ux = drift.X / speed, uy = drift.Y / speed;
        // The nearest place to them that can be reached in time: the farther ahead, the less certain is the line.
        for (double ahead = 4; ahead <= farthestM; ahead += 4)
        {
            Vec3? best = null;
            double least = double.PositiveInfinity;
            for (double aside = clearM; aside <= reachM - 2; aside += 1)
                foreach (int side in (int[])[1, -1])
                {
                    double half = Math.Sqrt(reachM * reachM - aside * aside);
                    if (2 * half / speed < BesideS) continue;
                    double x = at.X + ahead * ux - side * aside * uy, y = at.Y + ahead * uy + side * aside * ux;
                    if (secondsTo(x, y) is not { } s || (ahead + half) / speed - s - SettleS < BesideS) continue;
                    double cost = s + 4 * aside;
                    if (cost < least) (least, best) = (cost, new(x, y, 0));
                }
            if (best is not null) return best;
        }
        return null;
    }

    /// <summary>How near they will come to a place, when they go on as now. When they are past it, how far they are.</summary>
    public static double Passes(Vec3 at, Vec3 drift, Vec3 place)
    {
        double speed2 = drift.X * drift.X + drift.Y * drift.Y, dx = place.X - at.X, dy = place.Y - at.Y;
        double t = speed2 < 1e-6 ? 0 : Math.Max(0, (dx * drift.X + dy * drift.Y) / speed2);
        return Math.Sqrt(Math.Pow(dx - drift.X * t, 2) + Math.Pow(dy - drift.Y * t, 2));
    }
}
