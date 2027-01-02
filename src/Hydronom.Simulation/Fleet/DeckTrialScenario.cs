using Hydronom.Simulation.Basin;

namespace Hydronom.Simulation.Fleet;

/// <summary>
/// A short operation for the question whether the aircraft can take energy from the boat: two vehicles in the basin, one call that the aircraft can answer with what
/// it has, one that it cannot. Nothing here tells them to meet. The trouble begins when the meeting reaches a state, and neither of them knows about it.
/// </summary>
public static class DeckTrialScenario
{
    private const string Air = ConfluenceScenario.Demirag, Boat = ConfluenceScenario.Mavera;

    /// <param name="Expects">What must come out: "dock" (it takes energy from the boat and goes on), "safe" (any end is right that breaks nothing), "refuse" (no landing on the deck).</param>
    public sealed record Condition(string Name, string About, string Expects, double StartWh, double BoatWh, double WindMps, double WaveM, double FlowFactor, FleetEvent[] Events);

    private static FleetEvent At(string state, string kind, double after, double lasts, string? target = null, double a = 0, double b = 0, double c = 0) => new("dert-" + kind.ToLowerInvariant(), kind, "dock:" + state, after, lasts, target, a, b, c);

    public static readonly Condition[] Conditions =
    [
        new("calm", "Slow river, light wind", "dock", 128, 2400, 1, 0.03, 0.5, []),
        new("river", "The river of the normal variant", "dock", 128, 2400, 2.5, 0.05, 1.15, []),
        new("fast-river", "Twice the water of an ordinary day", "dock", 128, 2400, 3, 0.08, 2.0, []),
        new("wind-6", "Steady wind of 6 m/s", "dock", 128, 2400, 6, 0.08, 1.15, []),
        new("wind-9", "Steady wind of 9 m/s", "safe", 128, 2400, 9, 0.12, 1.15, []),
        new("gust", "Wind rises by 5 m/s during the descent", "safe", 128, 2400, 2.5, 0.06, 1.15, [At("DeckTracking", "Wind", 0, 90, null, 4, 3)]),
        new("waves", "Waves of 0.28 m that roll the boat", "safe", 128, 2400, 3, 0.28, 1.15, []),
        new("gnss-aircraft", "Place of the aircraft wrong by some meters", "dock", 128, 2400, 2.5, 0.05, 1.15, [At("Approaching", "GnssDegraded", 0, 400, Air, 3)]),
        new("gnss-both", "No satellites for the boat, poor ones for the aircraft", "safe", 128, 2400, 2.5, 0.05, 1.15, [At("RendezvousAccepted", "GnssLost", 20, 300, Boat), new("dert-2", "GnssDegraded", "dock:Approaching", 0, 400, Air, 2.5)]),
        new("radio-approach", "Radio gone while it hangs over the deck", "safe", 128, 2400, 2.5, 0.05, 1.15, [At("DeckTracking", "RfOutage", 0, 40, null, 1)]),
        new("radio-charging", "Radio gone for 45 s while the current flows", "dock", 128, 2400, 2.5, 0.05, 1.15, [At("Charging", "RfOutage", 120, 45, null, 1)]),
        new("camera-descent", "Camera dark for 5 s in the first descent", "dock", 128, 2400, 2.5, 0.05, 1.15, [At("Descending", "SensorLost", 2, 5, Air + "/aerial-camera")]),
        new("camera-gone", "Camera dark from the first descent on", "safe", 128, 2400, 2.5, 0.05, 1.15, [At("Descending", "SensorLost", 2, 3000, Air + "/aerial-camera")]),
        new("aircraft-low", "A battery fault takes 40 Wh while it asks: too little left to try it", "refuse", 128, 2400, 2.5, 0.05, 1.15, [At("SupportRequested", "EnergyDrop", 0, 2, Air, 40)]),
        new("boat-low", "The boat has little to give", "safe", 128, 1040, 2.5, 0.05, 1.15, []),
        new("boat-thruster", "One drive of the boat gives 60 percent", "safe", 128, 2400, 2.5, 0.05, 1.15, [new("dert-itici", "ActuatorWeak", "time", 30, 0, Boat, 0, 0.6)]),
        new("battery-drop", "The aircraft loses 20 Wh on its way to the boat", "safe", 128, 2400, 2.5, 0.05, 1.15, [At("Approaching", "EnergyDrop", 5, 20, Air, 20)])
    ];

    public static FleetScenario Build(int seed, string condition)
    {
        var c = Conditions.FirstOrDefault(q => q.Name == condition) ?? throw new ArgumentException($"Unknown condition {condition}. Known: {string.Join(", ", Conditions.Select(q => q.Name))}");
        var s = ConfluenceScenario.Build(seed, "normal");
        var land = s.Land!;
        var dice = new Random(seed * 7919 + 13);
        double angle = 2 * Math.PI * dice.NextDouble();
        // A place on the bank a good way from the station, that the aircraft can look at and come back from; and one that it cannot reach with what is then left.
        var stream = land.Rivers.First(r => r.Name == "Birleşen Irmak").Points.Where(p => Math.Abs(p.X) < 640 && Math.Abs(p.Y) < 640 && land.GroundZ(p.X, p.Y) < -3).ToArray();
        double Away(double x, double y) => Math.Sqrt(Math.Pow(x - s.BaseX, 2) + Math.Pow(y - s.BaseY, 2));
        var reach = stream.Where(p => Away(p.X, p.Y) is > 430 and < 620).ToArray();
        if (reach.Length == 0) reach = [stream.MaxBy(p => Away(p.X, p.Y))];
        var from = reach[dice.Next(reach.Length)];
        double off = (from.HalfWidthM + 30) * (dice.Next(2) == 0 ? 1 : -1);
        var near = (X: from.X - from.Ty * off, Y: from.Y + from.Tx * off);
        var far = s.Zones.Where(z => z.Id != "cinar-adasi").MaxBy(z => Math.Pow(z.X - s.BaseX, 2) + Math.Pow(z.Y - s.BaseY, 2))!;
        // The boat is at work somewhere on the same reach of the river, not beside the place.
        var berths = stream.Where(p => Math.Sqrt(Math.Pow(p.X - from.X, 2) + Math.Pow(p.Y - from.Y, 2)) is > 90 and < 220).ToArray();
        var berth = berths.Length > 0 ? berths[dice.Next(berths.Length)] : from;
        FleetCall Call(string id, double at, double x, double y, double std, double urgency) => new(id, at, Math.Round(x, 1), Math.Round(y, 1), std, "Deneme ihbarı: bu noktada kimse yok.", 1, urgency, null);
        return s with
        {
            Id = "confluence_deck_trial_" + c.Name, Name = "GÜVERTE DENEMESİ / " + c.About, NominalSeconds = 1800, MaxSeconds = 2700,
            Basin = s.Basin! with { FlowFactor = c.FlowFactor }, Zones = [], Sites = [], Boats = [], Shadows = [],
            Sea = s.Sea with { WindEastMps = Math.Round(c.WindMps * Math.Cos(angle), 2), WindNorthMps = Math.Round(c.WindMps * Math.Sin(angle), 2), SignificantWaveM = c.WaveM, WavePeriodS = c.WaveM > 0.2 ? 2.4 : s.Sea.WavePeriodS },
            Calls = [Call("ihbar-1", 10, near.X, near.Y, 25, 0.8), Call("ihbar-2", 60, far.X, far.Y, 60, 0.7)],
            Events = [.. s.Events.Where(e => e is { Kind: "BridgeDown", DelayS: 0 }), .. c.Events],
            Vehicles = [.. s.Vehicles.Where(v => v.Id is Air or Boat).Select(v => v.Id == Air ? v with { StartWh = c.StartWh } : v with { HomeIsStart = true, StartWh = c.BoatWh, X = Math.Round(berth.X, 1), Y = Math.Round(berth.Y, 1), YawDeg = Math.Round(Math.Atan2(-berth.Ty, -berth.Tx) * 180 / Math.PI) })],
            Supplies = [new(Boat, 6)]
        };
    }
}
