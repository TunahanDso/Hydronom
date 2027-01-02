namespace Hydronom.Core.Control;

/// <summary>Speed over ground with which a vehicle leaves the safety distance of something that stands still.</summary>
public static class WayOutRule
{
    /// <param name="along">Share of the way out that lies along the vehicle: 1 ahead, -1 astern. Across the way out there is nothing to gain before it has turned.</param>
    /// <param name="setMps">Speed with which the water carries the vehicle towards the obstacle. Slowly is right beside a post in still water. In a river the boat has to win
    /// against the water first, and a controller that is asked for a walk takes half a minute for that.</param>
    public static double SpeedMps(double along, double risk, bool hasReverse, double setMps)
    {
        double share = System.Math.Abs(along) < 0.25 || (along < 0.0 && !hasReverse) ? 0.0 : System.Math.Abs(along);
        double speed = System.Math.Clamp(0.12 + risk * 0.14, 0.14, 0.30) + 2.0 * System.Math.Clamp(setMps, 0.0, 0.5);
        return (along < 0.0 && hasReverse ? -share : share) * speed;
    }

    /// <summary>
    /// A hull that cannot push sideways lies beside something and the water sets it on: it needs its turn first, some six seconds in which it only drifts. So it begins while there is
    /// still that much room. Whoever goes on at speed, or is not coming nearer, is no case for this.
    /// </summary>
    public static bool BeginsNow(double clearanceM, double setMps, double closingMps, double speedMps) =>
        setMps > 0.08 && closingMps > 0.05 && speedMps < 0.5 && clearanceM < 6.0 * System.Math.Min(setMps, 0.5);
}
