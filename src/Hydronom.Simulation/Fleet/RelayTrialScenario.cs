using Hydronom.Core.Domain;

namespace Hydronom.Simulation.Fleet;

/// <summary>
/// Short operations in which the station and a vehicle at work do not hear each other any more. Nothing here tells anybody to relay: an antenna is damaged, somebody
/// waits beyond its reach, and the station has to notice, ask, and find somebody who can.
/// </summary>
public static class RelayTrialScenario
{
    private const string Air = ConfluenceScenario.Demirag, Boat = ConfluenceScenario.Mavera, Diver = ConfluenceScenario.Derun, Wheels = ConfluenceScenario.Arazi, Station = "GROUND";

    /// <param name="Expects">"relay": somebody carries the word on. "refuse": the aircraft may not do it and says why. "acoustic": the boat carries on what comes out of the water. "alone": nobody can help. "safe": any end is right that breaks nothing.</param>
    public sealed record Condition(string Name, string About, string Expects, string[] Groups, FleetEvent[] Events)
    {
        /// <summary>What the aircraft has at the start. There is no charger then.</summary>
        public double? AirWh { get; init; }
        /// <summary>A more urgent call that only the aircraft can answer.</summary>
        public double? OtherCallAtS { get; init; }
        /// <summary>True: the question is the diver at the broken bridge, not the vehicle in the valley.</summary>
        public bool Diving { get; init; }
        public bool BoatNear { get; init; }
        /// <summary>The antenna of the vehicle is damaged instead of the mast of the station.</summary>
        public bool OnVehicle { get; init; }
        public bool NoFault { get; init; }
    }

    public static readonly Condition[] Conditions =
    [
        new("all-good", "Both antennas are whole", "safe", ["B", "C"], []) { NoFault = true },
        new("mast", "The mast of the station is damaged, the valley lies beyond its reach", "relay", ["B", "C"], []),
        new("vehicle-antenna", "The antenna of Arazi is damaged", "relay", ["B", "C"], []) { OnVehicle = true },
        // With a damaged mast whoever stands at the base and hears both passes the words on without being asked. Only where nobody hears the vehicle does somebody have to go there,
        // so whatever is about the aircraft that was asked begins with the antenna of the vehicle.
        new("antenna-repaired", "The antenna of Arazi works again while the aircraft relays", "relay", ["C"], [new("anten-onarildi", "WeakAntenna", "task-active:role-", 100, 0, Wheels, 1)]) { OnVehicle = true },
        new("aircraft-low", "The aircraft has little energy and no charger", "refuse", ["C"], []) { AirWh = 84, OnVehicle = true },
        new("aircraft-busy", "Somebody in more danger needs the aircraft at the same time", "safe", ["C"], []) { OtherCallAtS = 215, OnVehicle = true },
        new("aircraft-silent", "The radio of the aircraft fails for 90 s while it relays", "safe", ["C"], [new("ucak-telsiz", "RfOutage", "task-active:role-", 80, 90, Air, 1)]) { OnVehicle = true },
        new("diver-near-boat", "Derun measures the bridge with Mavera within reach of sound", "acoustic", ["C"], []) { Diving = true, BoatNear = true, NoFault = true },
        new("diver-alone", "Derun measures the bridge and nobody is within reach of sound", "alone", ["C"], []) { Diving = true, NoFault = true },
        new("diver-noise", "Noise in the water takes 70 percent of the sound messages", "acoustic", ["C"], [new("gurultu", "AcousticNoise", "time", 30, 0, null, 0.7)]) { Diving = true, BoatNear = true, NoFault = true }
    ];

    public static FleetScenario Build(int seed, string condition)
    {
        var c = Conditions.FirstOrDefault(q => q.Name == condition) ?? throw new ArgumentException($"Unknown condition {condition}. Known: {string.Join(", ", Conditions.Select(q => q.Name))}");
        var s = ConfluenceScenario.Build(seed, "normal");
        var land = s.Land!;
        var events = s.Events.Where(e => e is { Kind: "BridgeDown", DelayS: 0 }).ToList();
        FleetVehicleSpec Of(string id) => s.Vehicles.First(v => v.Id == id);
        s = s with { NominalSeconds = 1800, MaxSeconds = 2700, Zones = [], Boats = [], Shadows = [], Sites = [], Calls = [], Id = "confluence_relay_trial_" + c.Name, Name = "RÖLE DENEMESİ / " + c.About };
        if (c.Diving)
        {
            var bridge = land.Bridges.First(b => b.Id == "kirik-kopru");
            var stream = land.Rivers.First(r => r.Name == "Birleşen Irmak").Points.Where(p => Math.Abs(p.X) < 640 && Math.Abs(p.Y) < 640 && land.GroundZ(p.X, p.Y) < -3).ToArray();
            double Off(double x, double y) => Math.Sqrt(Math.Pow(x - bridge.X, 2) + Math.Pow(y - bridge.Y, 2));
            // Within reach of sound but not beside the bridge; or as far away on the river as it goes.
            var berth = c.BoatNear ? stream.Where(p => Off(p.X, p.Y) > 120).MinBy(p => Off(p.X, p.Y)) : stream.MaxBy(p => Off(p.X, p.Y));
            var below = stream.Where(p => Off(p.X, p.Y) is > 40 and < 110).OrderBy(p => Math.Abs(Off(p.X, p.Y) - 70)).First();
            double heading = Math.Round(Math.Atan2(berth.Ty, berth.Tx) * 180 / Math.PI);
            return s with
            {
                Vehicles = [Of(Boat) with { HomeIsStart = true, X = Math.Round(berth.X, 1), Y = Math.Round(berth.Y, 1), YawDeg = heading }, Of(Diver) with { HomeIsStart = true, X = Math.Round(below.X, 1), Y = Math.Round(below.Y, 1) }],
                Supplies = [new(Boat, 6)], Chargers = [], Events = [.. events, .. c.Events]
            };
        }

        var radio = s.Links["rf"];
        var mast = new Vec3(s.BaseX, s.BaseY, s.BaseMastZ);
        var world = new SharedMarineWorld(s, seed);
        // Somebody in the hills whom only wheels can reach. The range that is left ends a little before them.
        var who = ConfluenceScenario.Build(seed, "normal").Sites.First(q => q.Id == "kisi-yamac") with { AppearsAtS = 0 };
        var place = new Vec3(who.X, who.Y, s.GroundZ(who.X, who.Y) + 1);
        double way = (place - mast).Length * Math.Pow(10, world.LinkLossDb(mast, place) / 40), share = Math.Round(Math.Clamp(0.8 * way / radio.RangeM, 0.05, 1), 3);
        if (!c.NoFault) events.Add(new(c.OnVehicle ? "anten-hasari" : "direk-hasari", "WeakAntenna", "time", 30, 0, c.OnVehicle ? Wheels : Station, share));
        var calls = new List<FleetCall> { new("ihbar-1", 20, who.X, who.Y, 10, "Yamaç Köyü'nde evi hasar gören biri yardım istiyor. Konumu biliniyor.", 1, 0.9, who.Id) };
        if (c.OtherCallAtS is { } at)
        {
            var far = ConfluenceScenario.Build(seed, "normal").Zones.MaxBy(z => Math.Pow(z.X - who.X, 2) + Math.Pow(z.Y - who.Y, 2))!;
            calls.Add(new("ihbar-2", at, far.X, far.Y, 60, "Deneme ihbarı: bu noktada kimse yok.", 1, 1.0));
        }
        return s with
        {
            Sites = [who], Calls = [.. calls], Events = [.. events, .. c.Events], Supplies = [new(Wheels, 4)], Chargers = c.AirWh is null ? s.Chargers : [],
            Vehicles = [Of(Air) with { StartWh = c.AirWh }, Of(Wheels)]
        };
    }
}
