using Hydronom.Core.Domain;

namespace Hydronom.Core.Fleet.Operation;

/// <summary>One place of work.</summary>
/// <param name="ReadyS">Second from which the work can begin. A place that waits for a check of another vehicle has a time that is only expected.</param>
/// <param name="Worth">Chance that there is work at all.</param>
public sealed record TourStop(string Id, Vec3 At, double WorkSeconds, double ReadyS, double Worth);

/// <summary>What the vehicle can still do.</summary>
/// <param name="PowerW">Power under way. What a steady current adds in one direction it takes away in the other, so over a way that ends at home only the mean counts.</param>
/// <param name="EnergyWh">Energy above the reserve.</param>
public sealed record TourVehicle(Vec3 From, double FreeS, double SpeedMps, double PowerW, double EnergyWh, Vec3 Home, double HomeByS);

/// <param name="Skipped">Places for which the time or the energy does not suffice with this order.</param>
/// <param name="Worth">Places that are done with this order, each with its chance that there is work.</param>
public sealed record TourPlan(string[] Order, string[] Skipped, double HomeS, double EnergyWh, double Worth = 0);

/// <summary>
/// Order of the places by the whole way, from here over all of them to home. The nearest place first leaves the far one to the end, where it costs a way of its own.
/// Among the orders that time and energy allow, the one with the most work done wins, then the one that is home first. All orders are compared, so the answer is exact.
/// </summary>
public static class TourPlanner
{
    /// <summary>With more places the nearest ones are planned. The next decision sees the others again.</summary>
    public const int MostStops = 11;

    /// <param name="mustStartReady">The first place must be one that is ready now. Nobody waits idle for a check that may find nothing.</param>
    public static TourPlan? Plan(TourVehicle v, IReadOnlyList<TourStop> all, bool mustStartReady = true)
    {
        var stops = all.OrderBy(s => s.ReadyS > v.FreeS).ThenBy(s => Way(v.From, s.At)).ThenBy(s => s.Id, StringComparer.Ordinal).Take(MostStops).ToArray();
        int n = stops.Length;
        if (n == 0 || !(v.SpeedMps > 0)) return null;
        // For each set of places and the last of it: the earliest end of the work there, and the place before.
        var end = new double[1 << n, n];
        var before = new int[1 << n, n];
        for (int set = 1; set < 1 << n; set++) for (int i = 0; i < n; i++) (end[set, i], before[set, i]) = (double.PositiveInfinity, -1);
        for (int i = 0; i < n; i++)
            if (!mustStartReady || stops[i].ReadyS <= v.FreeS) end[1 << i, i] = Math.Max(v.FreeS + Way(v.From, stops[i].At) / v.SpeedMps, stops[i].ReadyS) + stops[i].WorkSeconds;
        (double Worth, double HomeS, int Set, int Last) best = (0, double.PositiveInfinity, 0, -1);
        for (int set = 1; set < 1 << n; set++)
        {
            double worth = 0;
            for (int i = 0; i < n; i++) if ((set >> i & 1) != 0) worth += stops[i].Worth;
            for (int last = 0; last < n; last++)
            {
                double at = end[set, last];
                if (double.IsPositiveInfinity(at)) continue;
                double home = at + Way(stops[last].At, v.Home) / v.SpeedMps;
                // More work only costs more, so what does not fit now fits with no further place either.
                if (home > v.HomeByS || (home - v.FreeS) * v.PowerW / 3600 > v.EnergyWh) continue;
                if (worth > best.Worth + 1e-9 || (worth > best.Worth - 1e-9 && home < best.HomeS - 1e-9)) best = (worth, home, set, last);
                for (int next = 0; next < n; next++)
                {
                    if ((set >> next & 1) != 0) continue;
                    double then = Math.Max(at + Way(stops[last].At, stops[next].At) / v.SpeedMps, stops[next].ReadyS) + stops[next].WorkSeconds;
                    if (then < end[set | 1 << next, next]) (end[set | 1 << next, next], before[set | 1 << next, next]) = (then, last);
                }
            }
        }
        if (best.Last < 0) return null;
        var order = new List<string>();
        for (int set = best.Set, last = best.Last; last >= 0;)
        {
            order.Add(stops[last].Id);
            int previous = before[set, last];
            (set, last) = (set & ~(1 << last), previous);
        }
        order.Reverse();
        return new([.. order], [.. all.Select(s => s.Id).Where(id => !order.Contains(id))], best.HomeS, (best.HomeS - v.FreeS) * v.PowerW / 3600, best.Worth);
    }

    private static double Way(Vec3 a, Vec3 b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}
