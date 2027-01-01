using System.Globalization;
using Hydronom.Contracts;
using Hydronom.Core.Communication;
using Hydronom.Core.Domain;
using Hydronom.Core.Fleet.Operation;

namespace Hydronom.Runtime.Fleet;

/// <summary>
/// The vehicle as a member of a rescue in a river basin. It is asked by the station or by another vehicle, looks at its own chart, battery and work, and offers
/// or refuses. What it accepted it does by its own means: it finds the way, looks for the person with its own sensors and hands the supplies over. What it learns
/// on the way changes its own map, and that of the others when the group shares.
/// </summary>
public sealed partial class FleetVehicleAgent
{
    private readonly string? _relief;
    private readonly PersonTracker _persons = new();
    private readonly Dictionary<string, WayNotice> _ways = new(StringComparer.Ordinal);
    private readonly List<(double X, double Y, double R)> _shut = [];
    private readonly SupportDesk? _desk;
    private readonly HashSet<string> _orders = new(StringComparer.Ordinal);
    private readonly List<(string To, SupportUpdate Update, double At, int Times)> _ends = [];
    private readonly Dictionary<string, (Vec3 Sum, int Hits, double Last)> _changes = [];
    private (SupportCall Call, double UntilS)? _queued;
    private BasinBulletin? _bulletin;
    private double _waitsSince = -1;
    private double _riseM, _groundDirect = double.NegativeInfinity, _idleSince = -1;
    private int _kits, _wayNumber, _personNumber, _mapVersion;

    private bool Shares => _relief is not (null or "Independent");
    private bool Negotiates => _relief is "Support" or "Energy";
    private bool Rolls => _ability.Domains.Contains("ground");
    /// <summary>Camera that looks at people from the level of the vehicle.</summary>
    private string NearCamera => Rolls ? "ground-camera" : "surface-camera";
    /// <summary>Height of the place where the vehicle stands or comes down. Zero at sea.</summary>
    private double Floor => _relief is null ? 0 : _deckZ ?? _config.Home.Z - _riseM;
    private double? _deckZ;
    /// <summary>Height over the place where it stands or comes down.</summary>
    private double Up => _body.Position.Z - Floor;

    public string[]? EquipmentOrders => _orders.Count == 0 ? null : [.. _orders.Order(StringComparer.Ordinal)];
    public IReadOnlyList<PersonTracker.Person> Persons => _persons.People;
    public IReadOnlyCollection<WayNotice> KnownWays => _ways.Values;
    public IReadOnlyList<SupportCase> OwnCalls => _desk?.Cases ?? [];
    public int KitsLeft => _kits;

    /// <summary>What the vehicle knows and asked for, for a viewer. Null outside a rescue.</summary>
    public FleetReliefDetailV1? DescribeRelief()
    {
        if (_relief is null) return null;
        static double R(double v, int d = 1) => Math.Round(v, d);
        return new(_kits, R(_riseM, 2), SeeksGround, Relayed, _queued?.Call.CallId,
            [.. _persons.People.Select(p => new FleetKnownPersonV1(p.Id, R(p.At(Now).X), R(p.At(Now).Y), R(p.StdAt(Now)), R(p.LogOdds, 2), R(p.SpeedMps, 2), p.Supplied, [.. p.SeenBy.Order(StringComparer.Ordinal)]))],
            [.. _ways.Values.Select(w => new FleetKnownWayV1(w.NoticeId, w.Kind, w.For, w.X, w.Y, w.RadiusM, w.WidthM, w.SeenBy))],
            [.. OwnCalls.Select(c => new FleetSupportV1(c.Call.CallId, c.Call.Revision, c.Call.Caller, c.Call.Kind, c.Call.X, c.Call.Y, c.Call.Urgency, c.State.ToString(), c.Helper, c.Reason, R(c.OpenedS), R(c.UntilS), R(c.Progress, 2),
                [.. c.Offers.Select(o => new FleetSupportOfferV1(o.Helper, o.Reason, o.ArrivesInS, o.WorkS, o.EnergyWh, o.ReserveAfterWh, o.OwnImportance, o.Confidence, o.Possible ? R(SupportDesk.Weight(c.Call, o)) : null))]))])
        { Docking = DescribeDocking() };
    }

    // ---- What the vehicle hears ----

    /// <summary>True when the message belongs to the rescue and is dealt with.</summary>
    private bool ReceiveRelief(HydronomEnvelope envelope, FleetInboxV1 message)
    {
        if (_relief is null) return false;
        if (envelope.SourceNodeId == _config.GroundId && (message.Via ?? _config.GroundId) == _config.GroundId && message.Link == "rf") _groundDirect = Now;
        if (Negotiates) PassOn(envelope, message);
        bool mine = envelope.TargetNodeId == _config.VehicleId;
        switch (envelope.Payload)
        {
            case SupportCall c when envelope.IsBroadcast || mine: Offer(c); return true;
            case SupportAward a when mine && a.Helper == _config.VehicleId: Take(a); return true;
            case SupportCancel c when mine: CalledOff(c); return true;
            case SupportReceipt r when mine: _ends.RemoveAll(e => e.Update.CallId == r.CallId && e.Update.Revision <= r.Revision); return true;
            case DeckBeacon or DeckRequest: return ReceiveDeck(envelope);
            case SupportOffer or SupportAnswer or SupportUpdate when mine: _desk?.Receive(Now, envelope.Payload); return true;
            case PersonReport p when Shares: _persons.Add(p, _config.VehicleId); return true;
            case WayNotice w when Shares: Learn(w); return true;
            case BasinBulletin b when _bulletin is null || b.AtS > _bulletin.AtS: (_bulletin, _riseM) = (b, b.RiseM); Gauge(b.AtS, b.RiseM); Soak(b.SoilWater); return true;
            case SupportCall or SupportAward or SupportCancel or SupportReceipt or SupportOffer or SupportAnswer or SupportUpdate or PersonReport or WayNotice or BasinBulletin: return true;
        }
        return false;
    }

    /// <summary>
    /// Who has not heard the station itself for a while says so in its own track. Whoever hears both passes the words on once, unchanged; the receivers know a
    /// message that they already have by its number.
    /// </summary>
    private void PassOn(HydronomEnvelope envelope, FleetInboxV1 message)
    {
        if (message.Link != "rf" || Submerged || Now - _groundDirect > 8 || envelope.TargetNodeId == _config.VehicleId) return;
        bool Seeks(string id) => _peers.TryGetValue(id, out var p) && p.Track.SeeksGround && Now - p.HeardS < 20;
        bool up = envelope.TargetNodeId == _config.GroundId && Seeks(envelope.SourceNodeId) && message.Via != _config.GroundId;
        bool down = envelope.SourceNodeId == _config.GroundId && (envelope.IsBroadcast ? _peers.Keys.Any(Seeks) : Seeks(envelope.TargetNodeId));
        if (!up && !down) return;
        Forward(envelope, ["rf"]);
        Relayed++;
    }

    public long Relayed { get; private set; }
    private bool SeeksGround => _relief is not null && Now - _groundDirect > 12;

    // ---- The map of the vehicle ----

    private (int Version, double Rise, WayMap Map)? _wayMap;
    private readonly Dictionary<(int, int), WayMap.Field> _fields = [];

    private double ChartZ(double x, double y)
    {
        if (_config.Depths is not { } d) return 0;
        double u = Math.Clamp((x - d.MinX) / d.StepM, 0, d.Columns - 1.001), v = Math.Clamp((y - d.MinY) / d.StepM, 0, d.GroundZ.Length / d.Columns - 1.001);
        int c = (int)u, r = (int)v, i = r * d.Columns + c;
        double fx = u - c, fy = v - r;
        return (d.GroundZ[i] * (1 - fx) + d.GroundZ[i + 1] * fx) * (1 - fy) + (d.GroundZ[i + d.Columns] * (1 - fx) + d.GroundZ[i + d.Columns + 1] * fx) * fy - _riseM;
    }

    private byte CoverAt(double x, double y)
    {
        if (_config.Land is not { } l) return LandTravel.Meadow;
        int c = Math.Clamp((int)((x - l.MinX) / l.StepM), 0, l.Columns - 1), r = Math.Clamp((int)((y - l.MinY) / l.StepM), 0, l.Cover.Length / l.Columns - 1);
        return l.Cover[r * l.Columns + c];
    }

    private void Learn(WayNotice w)
    {
        if (!double.IsFinite(w.X + w.Y + w.RadiusM + w.WidthM) || !_ways.TryAdd(w.NoticeId, w)) return;
        Note($"knows of {w.Kind} for {w.For} at ({w.X:F0},{w.Y:F0}) from {w.SeenBy}");
        if (w.For == (Rolls ? "land" : _ability.ControlsHeight ? "underwater" : "surface")) _mapVersion++;
    }

    private void Notice(string kind, string whom, double x, double y, double radius, double width = 0)
    {
        if (_ways.Values.Any(w => w.Kind == kind && Math.Pow(w.X - x, 2) + Math.Pow(w.Y - y, 2) < Math.Pow(kind == "bridge-down" ? 60 : 3.5, 2))) return;
        var notice = new WayNotice($"{_config.VehicleId}-yol-{++_wayNumber}", _config.VehicleId, Math.Round(Now, 1), kind, whom, Math.Round(x, 1), Math.Round(y, 1), Math.Round(radius, 1)) { WidthM = Math.Round(width, 1) };
        Learn(notice);
        if (Shares) Send("BROADCAST", notice, MessagePriority.High);
    }

    private const double MapCellM = 4;

    /// <summary>Where this vehicle can go, by the chart, the river gauge and everything that somebody found on the way.</summary>
    private WayMap Ways()
    {
        double soon = Rolls ? RisesM(FloodAheadS) : 0;
        if (_wayMap is { } known && known.Version == _mapVersion && Math.Abs(known.Rise - _riseM - soon) < 0.15) return known.Map;
        _fields.Clear();
        double half = _config.AreaHalfM;
        int n = (int)Math.Ceiling(2 * half / MapCellM);
        var shut = new bool[n * n];
        void Close(double x, double y, double r)
        {
            int reach = (int)Math.Ceiling(r / MapCellM), cx = (int)((x + half) / MapCellM), cy = (int)((y + half) / MapCellM);
            for (int j = Math.Max(0, cy - reach); j <= Math.Min(n - 1, cy + reach); j++)
                for (int i = Math.Max(0, cx - reach); i <= Math.Min(n - 1, cx + reach); i++)
                    if (Math.Pow((i + 0.5) * MapCellM - half - x, 2) + Math.Pow((j + 0.5) * MapCellM - half - y, 2) <= r * r) shut[j * n + i] = true;
        }
        void Strip(FleetBridgeV1 b, double halfWidth, Func<double, bool> closed)
        {
            double dx = b.BX - b.AX, dy = b.BY - b.AY, length = Math.Sqrt(dx * dx + dy * dy);
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                {
                    double x = (i + 0.5) * MapCellM - half - b.AX, y = (j + 0.5) * MapCellM - half - b.AY, u = (x * dx + y * dy) / length;
                    if (u >= 0 && u <= length && Math.Abs(-x * dy + y * dx) / length <= halfWidth && closed(u - length / 2)) shut[j * n + i] = true;
                }
        }
        double keep = Rolls ? 1.0 : 1.5, level = _ability.ControlsHeight ? -1 : 0;
        foreach (var c in _config.Chart)
            if (Rolls ? c.TopZ > ChartZ(c.X, c.Y) + 0.2 && c.Kind != "rock" || c.TopZ > ChartZ(c.X, c.Y) + 0.4 && c.TopZ > 0.2 : c.TopZ - _riseM > level - _ability.HalfHeightM - 0.8)
                Close(c.X, c.Y, c.RadiusM + _ability.RadiusM + keep);
        foreach (var (x, y, r) in _shut) Close(x, y, r);
        foreach (var (x, y) in _mud) Close(x, y, 3);
        foreach (var (x, y) in _room) Close(x, y, 3);
        var bridges = _config.Land?.Bridges ?? [];
        var wrecks = _config.Land?.Doubtful ?? [];
        double Off(FleetBridgeV1 b, WayNotice w) => Math.Pow((b.AX + b.BX) / 2 - w.X, 2) + Math.Pow((b.AY + b.BY) / 2 - w.Y, 2);
        // A notice means the nearest bridge of all, also one that the chart already calls broken. Otherwise news about that one would close a bridge that stands.
        var fallen = _ways.Values.Where(w => w.Kind == "bridge-down").Select(w => bridges.Concat(wrecks).MinBy(b => Off(b, w))).OfType<FleetBridgeV1>().ToHashSet(ReferenceEqualityComparer.Instance);
        foreach (var w in _ways.Values)
        {
            if (w.Kind == "blocked" && w.For == (Rolls ? "land" : "surface")) Close(w.X, w.Y, w.RadiusM + _ability.RadiusM + 0.8);
        }
        if (!Rolls && !_ability.ControlsHeight)
            foreach (var d in wrecks.Concat(bridges.Where(fallen.Contains)))
            {
                // Nobody passes the wreck of a bridge on a guess. A measured gap opens it, as wide as the hull leaves it.
                var gap = _ways.Values.Where(w => w.Kind == "clear" && Off(d, w) < 100 * 100).OrderByDescending(w => w.WidthM).FirstOrDefault();
                double dx = d.BX - d.AX, dy = d.BY - d.AY, length = Math.Sqrt(dx * dx + dy * dy);
                double at = gap is null ? 0 : ((gap.X - (d.AX + d.BX) / 2) * dx + (gap.Y - (d.AY + d.BY) / 2) * dy) / length, free = gap is null ? -1 : gap.WidthM / 2 - _ability.RadiusM - 0.5;
                Strip(d, 12, u => Math.Abs(u - at) > free);
            }
        double pace = 1 / Math.Max(0.1, _ability.CruiseMps), deep = -(_ability.HalfHeightM + ReliefKeelM + (_ability.ControlsHeight ? 0.8 : 0));
        double around = _ability.RadiusM + 1;
        double Cost(double x, double y)
        {
            if (shut[Math.Min(n - 1, (int)((y + half) / MapCellM)) * n + Math.Min(n - 1, (int)((x + half) / MapCellM))]) return double.PositiveInfinity;
            double z = ChartZ(x, y);
            if (!Rolls)
            {
                // The whole hull has to float, whichever way it points, also when the vehicle is a meter beside the place where it believes to be.
                for (int k = 0; k < 8 && z < deep; k++) z = Math.Max(z, ChartZ(x + around * Rim[k].X, y + around * Rim[k].Y));
                return z < deep ? pace : double.PositiveInfinity;
            }
            byte cover = CoverAt(x, y);
            if (cover == LandTravel.Bridge) return double.PositiveInfinity; // Only along its line, from end to end.
            if (z < DryM + soon) return double.PositiveInfinity; // Dry now is not enough where the river comes up while somebody is on the way.
            // Whether it can be driven follows from the slope. The steepest side makes it dearer: the edge of a bank beside a level road is as steep as the bank.
            double Rise(double dx, double dy) => Math.Max(Math.Abs(ChartZ(x + dx, y + dy) - z), Math.Abs(ChartZ(x - dx, y - dy) - z)) / 3;
            double slope = SlopeAt(x, y), rx = Rise(3, 0), ry = Rise(0, 3);
            return LandTravel.SecondsPerMeter(cover, slope, _soil) * (SankBefore(cover, slope) ? 20 : 1) * (1 + 6 * Math.Max(0, Math.Sqrt(rx * rx + ry * ry) - 0.2));
        }
        // A bridge is entered in line with it, from some meters before its head.
        WayMap.Link Over(FleetBridgeV1 b)
        {
            double dx = b.BX - b.AX, dy = b.BY - b.AY, l = Math.Sqrt(dx * dx + dy * dy), ahead = 7 / l;
            return new(b.AX - ahead * dx, b.AY - ahead * dy, b.BX + ahead * dx, b.BY + ahead * dy, 4.5, LandTravel.SecondsPerMeter(LandTravel.Bridge, 0));
        }
        var stand = !Rolls ? null : bridges.Where(b => !fallen.Contains(b) && !_shut.Any(s => Over(b).On(s.X, s.Y) is not null)).Select(Over).ToArray();
        var map = new WayMap(half, MapCellM, Cost, Rolls ? 7 : _ability.ControlsHeight ? 6 : 12, stand);
        _wayMap = (_mapVersion, _riseM + soon, map);
        return map;
    }

    /// <summary>Water that a hull wants below its keel on the chart. Whoever measures the depth below itself needs less for the errors of the chart.</summary>
    private double ReliefKeelM => _sounds ? 0.5 + 0.35 * _setsMps : 0.7;
    private bool _sounds;
    /// <summary>How much faster than 0.6 m/s the water runs around the hull, at most 1 m/s more. In a flood a boat does not lie still beside a bank, so it stays farther off.</summary>
    private double _setsMps, _flowMps = double.NaN;
    /// <summary>The current here as the boat feels it, without its short swings.</summary>
    private Vec3 _flow;

    private void Drift()
    {
        if (!Every("drift", 1)) return;
        double now = Flat(_body.DriftMps);
        _flow = double.IsNaN(_flowMps) ? _body.DriftMps with { Z = 0 } : _flow + (_body.DriftMps with { Z = 0 } - _flow) * 0.1;
        _flowMps = double.IsNaN(_flowMps) ? now : _flowMps + 0.05 * (now - _flowMps);
        double sets = Math.Clamp(_flowMps - 0.6, 0, 1);
        if (Math.Abs(sets - _setsMps) > 0.25 || sets == 0 && _setsMps > 0 && _flowMps < 0.5) (_setsMps, _mapVersion) = (Math.Round(sets, 2), _mapVersion + 1);
    }

    private (double X, double Y)[] _room = [];

    /// <summary>Nobody drives over somebody whom it knows of. The way leads around them, also where it goes to somebody else.</summary>
    private void GiveRoom()
    {
        if (_ability.PoweredLift || _ability.ControlsHeight || !Every("room", 2)) return;
        var now = _persons.People.Where(p => p.LogOdds >= PersonTracker.Likely && Now - p.AtS < 1200).Select(p => p.At(Now)).Select(p => (p.X, p.Y)).ToArray();
        if (now.Length == _room.Length && now.All(p => _room.Any(o => Math.Pow(o.X - p.X, 2) + Math.Pow(o.Y - p.Y, 2) < 9))) return;
        (_room, _mapVersion) = (now, _mapVersion + 1);
    }

    private double _soil;

    /// <summary>
    /// The gentlest slope on which the wheels have spun, for each cover, and how much water the soil held. The next bank of the same kind will hold them no better: such ground is
    /// taken only when nothing else leads there, and it counts in what an offer promises. Forgotten when the soil dries.
    /// </summary>
    private readonly Dictionary<byte, (double Slope, double Soil)> _sank = [];
    /// <summary>On gentler ground than this it was not the slope that stopped it.</summary>
    private const double SlopeCountsFrom = 0.1;
    private double SlopeAt(double x, double y)
    {
        double sx = (ChartZ(x + 3, y) - ChartZ(x - 3, y)) / 6, sy = (ChartZ(x, y + 3) - ChartZ(x, y - 3)) / 6;
        return Math.Sqrt(sx * sx + sy * sy);
    }
    private bool SankBefore(byte cover, double slope) => _sank.TryGetValue(cover, out var s) && slope >= s.Slope - 0.01 && _soil >= s.Soil - 0.05;
    private void Sank(Vec3 at)
    {
        byte cover = CoverAt(at.X, at.Y);
        double slope = SlopeAt(at.X, at.Y);
        if (slope < SlopeCountsFrom || SankBefore(cover, slope)) return;
        _sank[cover] = (slope, _soil);
        Note($"wheels do not hold on a slope of {100 * slope:F0} % here: keeps to gentler ground of this kind");
    }

    /// <summary>Wet soil changes where wheels get on, so the map is made anew when it got wetter or dryer.</summary>
    private void Soak(double? water)
    {
        if (!Rolls || water is not { } w || !double.IsFinite(w) || Math.Abs(w - _soil) < 0.03) return;
        if (w < _soil - 0.1) _mud.Clear();
        (_soil, _mapVersion) = (Math.Clamp(w, 0, 1), _mapVersion + 1);
    }
    private static readonly (double X, double Y)[] Rim = [.. Enumerable.Range(0, 8).Select(k => (Math.Cos(k * Math.PI / 4), Math.Sin(k * Math.PI / 4)))];

    /// <summary>
    /// Nearest place to stop at. A boat that stops loses the grip of its way: wind and current set it aside while it turns. So there has to be free water around it.
    /// </summary>
    private (double X, double Y)? NearestStop(double x, double y, double within)
    {
        var map = Ways();
        if (Rolls) return map.NearestFree(x, y, within);
        for (double r = 0; r <= within; r += 2)
            for (int k = 0; k < (r == 0 ? 1 : 16); k++)
            {
                double u = x + r * Math.Cos(k * Math.PI / 8), v = y + r * Math.Sin(k * Math.PI / 8);
                if (map.Free(u, v) && Rim.All(q => map.Free(u + 6 * q.X, v + 6 * q.Y))) return (u, v);
            }
        return null;
    }

    // ---- Water below the keel ----

    private readonly Dictionary<double, (double At, double UnderM, double Mps)> _under = [];
    private (double Since, Vec3 To)? _pushesOff;
    private const double LeastWaterM = 0.35;

    private void Sound(FleetReturnV1 r, double at)
    {
        // How fast it gets shallower there, over about a second and a half: one reading is only good to some centimeters.
        double mps = _under.TryGetValue(r.BearingDeg, out var was) && at - was.At is > 0 and < 1.5 and var dt ? was.Mps + dt / (1.5 + dt) * ((r.RangeM - was.UnderM) / dt - was.Mps) : 0;
        _under[r.BearingDeg] = (at, r.RangeM, mps);
        if (!_sounds) { _sounds = true; _mapVersion++; }
    }

    // ---- Dry ground below the wheels ----

    private const double DryM = 0.35, FloodAheadS = 240;
    private readonly Queue<(double AtS, double RiseM)> _gauge = new();
    private double _risesMps;
    private (double Since, Vec3 To)? _climbs;

    /// <summary>The river gauge of the last minutes says how fast the water comes up.</summary>
    private void Gauge(double atS, double riseM)
    {
        _gauge.Enqueue((atS, riseM));
        while (_gauge.Count > 2 && atS - _gauge.ElementAt(1).AtS >= 60) _gauge.Dequeue();
        var first = _gauge.Peek();
        if (atS - first.AtS >= 20) _risesMps = Math.Max(0, (riseM - first.RiseM) / (atS - first.AtS));
    }

    private double RisesM(double withinS) => Math.Min(1.2, _risesMps * withinS);

    private bool OnBridge(Vec3 p) => (_config.Land?.Bridges ?? []).Concat(_config.Land?.Doubtful ?? []).Any(b =>
    {
        double dx = b.BX - b.AX, dy = b.BY - b.AY, l = Math.Sqrt(dx * dx + dy * dy), u = ((p.X - b.AX) * dx + (p.Y - b.AY) * dy) / l, v = Math.Abs(-(p.X - b.AX) * dy + (p.Y - b.AY) * dx) / l;
        return u > -10 && u < l + 10 && v < 7;
    });

    /// <summary>
    /// A wheeled vehicle leaves ground that the river takes. Driving, it turns away from water that has come over its road; waiting, it goes up before the water is there.
    /// The nearest higher ground counts that it can reach in a straight line without going down first.
    /// </summary>
    private bool KeepDry()
    {
        if (_relief is null || !Rolls || !_body.HasEstimate || !_body.KnowsPlace) return false;
        if (!_tellsWater)
        {
            // The planner bends a way around what stands in it. Beside a bridge there is no ground for that, whatever stands there.
            _tellsWater = true;
            _body.WaterBelowM = (x, y) => Ways().Free(x, y) ? 10 : double.NegativeInfinity;
        }
        var p = _body.Position with { Z = 0 };
        if (_climbs is { } on)
        {
            if (Now - on.Since < 0.5 || Now - on.Since < 90 && _body.HasLeg && Flat(on.To - p) > 2.5) return true;
            _climbs = null;
            (_stepBegun, _travel) = (false, null);
            return false;
        }
        double here = ChartZ(p.X, p.Y);
        if (here >= DryM + (_body.HasLeg ? 0 : RisesM(FloodAheadS)) || OnBridge(p) || !Every("keep-dry", 5)) return false;
        double wanted = DryM + RisesM(FloodAheadS) + 0.3, least = double.PositiveInfinity;
        Vec3? to = null;
        for (double r = 6; r <= 160 && to is null; r += 4)
            for (int k = 0; k < 32; k++)
            {
                double c = Math.Cos(k * Math.PI / 16), s = Math.Sin(k * Math.PI / 16), before = here, worst = 0;
                if (ChartZ(p.X + r * c, p.Y + r * s) < wanted || !Ways().Free(p.X + r * c, p.Y + r * s)) continue;
                bool goes = true;
                for (double q = 3; q <= r && goes; q += 3)
                {
                    double z = ChartZ(p.X + q * c, p.Y + q * s);
                    worst = Math.Max(worst, Math.Abs(z - before) / 3);
                    goes = z > here - 0.15 && worst < 0.35 && CoverAt(p.X + q * c, p.Y + q * s) != LandTravel.Bridge;
                    before = z;
                }
                if (goes && worst < least) (least, to) = (worst, p + new Vec3(r * c, r * s, 0));
            }
        if (to is not { } up) { if (Every("no-dry", 120)) Note($"the water comes to ({p.X:F0},{p.Y:F0}) and no higher ground is near"); return false; }
        Note($"the water comes: {here:F2} m above it at ({p.X:F0},{p.Y:F0}), {_risesMps * 60:F2} m a minute; goes up to ({up.X:F0},{up.Y:F0})");
        ClimbsUp++;
        _climbs = (Now, up);
        _legSpeed = null;
        _body.Escape(up, _ability.CruiseMps);
        return true;
    }

    public int ClimbsUp { get; private set; }

    // ---- Wheels that turn and do not get on ----

    private readonly List<Vec3> _track = [];
    private readonly List<(double X, double Y)> _mud = [];
    private (double At, Vec3 P, double Wh)? _pulls;
    /// <summary>Stuck since, where, how often it has tried to get out, and until when it rests with its drives off.</summary>
    private (double Since, Vec3 From, int Tries, double RestsUntilS)? _bogged;
    private const double PullsS = 6, TriesS = 9;

    public int BoggedDown { get; private set; }

    private double? _rangedAt, _blindSince, _edgeSince;
    /// <summary>A vehicle that looks five times a second has come four meters without a look by then, and it stops within two.</summary>
    private const double UnseenS = 2, BlindWorkS = 120;
    private bool IsBoat => !Rolls && !_ability.PoweredLift && !_ability.ControlsHeight;
    private bool Blind => (Rolls || IsBoat) && _relief is not null && _rangedAt is { } at && Now - at > UnseenS;

    /// <summary>With the usual quality of its position a vehicle keeps to the middle of a road or a bridge. What is worse than this is worth a look at the edges.</summary>
    private const double UsualStdM = 1;

    /// <summary>
    /// Whether the edge of a bridge or the river lies within the error that the vehicle itself reports for its position, two standard deviations to the side and half its body.
    /// Two meters beside the believed line are nothing on a meadow and a fall on a bridge.
    /// </summary>
    private bool NearAnEdge()
    {
        double std = _body.PositionStdM;
        if (!Rolls || _relief is null || !_body.HasEstimate || !(std > (_edgeSince is null ? UsualStdM : 0.85 * UsualStdM))) return false;
        double reach = 2 * std + _ability.RadiusM;
        var p = _body.Position;
        foreach (var b in _config.Land?.Bridges ?? [])
        {
            double dx = b.BX - b.AX, dy = b.BY - b.AY, l = Math.Sqrt(dx * dx + dy * dy), u = ((p.X - b.AX) * dx + (p.Y - b.AY) * dy) / l, v = Math.Abs(-(p.X - b.AX) * dy + (p.Y - b.AY) * dx) / l;
            // Before the head there is firm ground to wait on. The deck itself ends at its edge.
            if (u > -9 && u < l + 9 && v < b.HalfWidthM + reach) return reach > b.HalfWidthM;
        }
        for (int i = 0; i < 16; i++)
        {
            double a = i * Math.PI / 8, x = p.X + reach * Math.Cos(a), y = p.Y + reach * Math.Sin(a);
            if (_config.Land is not null && CoverAt(x, y) == LandTravel.Water || ChartZ(x, y) < _riseM) return true;
        }
        return false;
    }

    /// <summary>Wheels that do not know well enough where they are stand still beside an edge until they do. A work that waits too long goes back.</summary>
    private bool WaitToKnow()
    {
        if (!NearAnEdge())
        {
            if (_edgeSince is { } since) Note($"knows its place again to {_body.PositionStdM:F1} m after {Now - since:F0} s and goes on");
            _edgeSince = null;
            return false;
        }
        if (_edgeSince is null)
        {
            _edgeSince = Now;
            Note($"stops at ({_body.Position.X:F0},{_body.Position.Y:F0}): its place is known to {_body.PositionStdM:F1} m and the edge is nearer");
        }
        if (_body.HasLeg) _body.Clear();
        (_moved, _pulls) = (null, null);
        if (Now - _edgeSince.Value > BlindWorkS && _work is { } w && w.Kind != "return" && w.Id != "local:return") EndWork("Failed", "POSITION_UNCERTAIN");
        return true;
    }

    /// <summary>
    /// Nothing but its own range sensor tells a vehicle what lies on its way since the map was drawn. Without it wheels stand still, and a boat keeps its place against the
    /// current: a boat that sailed on ran onto a drifting trunk. It still moves aside for what it knows of. A work that waits too long goes back, so that somebody else may get it.
    /// </summary>
    private bool WaitToSee()
    {
        if (!Blind)
        {
            if (_blindSince is { } since)
            {
                Note($"sees {(Rolls ? "the road" : "the water")} again after {Now - since:F0} s and goes on");
                if (IsBoat) _stepBegun = false; // Its way was given up for the place that it kept.
            }
            _blindSince = null;
            return false;
        }
        if (_blindSince is null)
        {
            _blindSince = Now;
            Note($"stops at ({_body.Position.X:F0},{_body.Position.Y:F0}): no range sensor has looked at the {(Rolls ? "road" : "water")} for {Now - _rangedAt!.Value:F0} s");
        }
        if (IsBoat)
        {
            if (Evade()) return true;
            // With an aircraft on its way to the deck or on it the boat keeps its place anyway, and the deck goes on with its work.
            if (_carrying is not null && _body.HasLeg && _body.RemainingRoute.Count == 0) return false;
        }
        Stay("Blind");
        (_moved, _pulls) = (null, null);
        if (Now - _blindSince.Value > BlindWorkS && _work is { } w && w.Kind != "return" && w.Id != "local:return") EndWork("Failed", "SENSOR_LOST");
        return true;
    }

    /// <summary>
    /// Drives that take the power of a climb while the vehicle stays where it is dig it in deeper and empty the battery. It stops at once, backs out by its own
    /// track, and keeps the place closed on its map. When that does not help either it rests between the tries, and tries only what the reserve allows.
    /// </summary>
    private bool FreeWheels()
    {
        if (_relief is null || !Rolls || !_body.HasEstimate || !_body.KnowsPlace) return false;
        var p = _body.Position;
        if (_bogged is { } b)
        {
            double moved = Flat(p - b.From);
            // Two meters are out, unless it still drives on and the time of the try has not passed.
            if (moved > 5 || moved > 2 && b.Tries > 0 && (_body.HasLeg ? _pulls is not { } pull || Now - pull.At >= TriesS : b.RestsUntilS <= Now))
            {
                Note($"is out of the mud at ({p.X:F0},{p.Y:F0}) after {Now - b.Since:F0} s and {b.Tries} tries");
                (_bogged, _pulls, _stepBegun, _travel) = (null, null, false, null);
                return false;
            }
            if (Now < b.RestsUntilS) return true;
            if (_body.HasLeg)
            {
                if (_pulls is { } u && Now - u.At < TriesS) return true;
                _body.Clear();
                double rests = Math.Min(300, 15 * Math.Pow(2, b.Tries));
                Note($"does not get out at ({p.X:F0},{p.Y:F0}), try {b.Tries}: drives off for {rests:F0} s");
                _bogged = b with { RestsUntilS = Now + rests };
                if (b.Tries == 2) { if (_work is { } w && w.Kind != "return") EndWork("Failed", "BOGGED_DOWN"); Notice("blocked", "land", p.X, p.Y, 3); }
                return true;
            }
            double tryWh = _pulls is { Wh: > 0 } last ? Math.Max(3, _body.DrawnWh - last.Wh) : 4;
            if (_body.RemainingWh - tryWh - WaitAtHomeWh < ReserveWh) { _bogged = b with { RestsUntilS = Now + 60 }; return true; }
            // Back by the track at first. When that fails, ahead, and so on: which way is easier only the ground knows. But wheels that hold badly slide on down a bank, so no
            // try leads toward the river, and the next direction that stays dry takes its place.
            double yaw = _body.YawDeg * Math.PI / 180, here = ChartZ(p.X, p.Y), safe = DryM + RisesM(FloodAheadS) + 0.6;
            Vec3 Off(double turn, double m) => p + new Vec3(m * Math.Cos(yaw + turn), m * Math.Sin(yaw + turn), 0);
            // Where it has just driven the ground did hold, so its own track may lead down a little farther than a new way.
            bool Dry(Vec3 q, double down = 0.1) => ChartZ(q.X, q.Y) >= Math.Min(here - down, safe);
            var back = _track.AsEnumerable().Reverse().Where(q => Flat(q - p) > 1.5).Take(8).ToArray();
            if (back.Length == 0) back = [Off(Math.PI, 4), Off(Math.PI, 8)];
            double? way = ((double[])[0, 0.8, -0.8, 1.6, -1.6, 2.4, -2.4, Math.PI]).Where(a => Dry(Off(a, 3)) && Dry(Off(a, 5.5)) && Dry(Off(a, 8))).Select(a => (double?)a).FirstOrDefault();
            bool backs = Array.TrueForAll(back, q => Dry(q, 0.5)) && (b.Tries % 2 == 0 || way is null);
            if (!backs && way is null)
            {
                _bogged = b with { RestsUntilS = Now + 60 };
                if (Every("no-dry-way-out", 300)) Note($"every way out at ({p.X:F0},{p.Y:F0}) leads toward the water: stays and waits");
                return true;
            }
            _pulls = (Now, p, _body.DrawnWh);
            _bogged = b with { Tries = b.Tries + 1 };
            if (backs) _body.Back("FleetBackOut", back, 0.8);
            else _body.Go("FleetPullOut", [Off(way!.Value, 8)], 1.2, 0.8, false);
            return true;
        }
        if (_track.Count == 0 || Flat(_track[^1] - p) > 1) { _track.Add(p); if (_track.Count > 40) _track.RemoveAt(0); }
        if (!_body.HasLeg || _pulls is not { } since || Flat(since.P - p) > 0.8) { _pulls = (Now, p, _body.DrawnWh); return false; }
        if (Now - since.At < PullsS) return false;
        double watts = (_body.DrawnWh - since.Wh) * 3600 / (Now - since.At);
        if (watts < 4 * NominalPowerW()) { if (Now - since.At > 2 * PullsS) _pulls = (Now, p, _body.DrawnWh); return false; }
        double ahead = _body.YawDeg * Math.PI / 180;
        Note($"wheels turn and it stays at ({p.X:F0},{p.Y:F0}), {watts:F0} W, pitch {_body.PitchDeg:F0}°: backs out");
        BoggedDown++;
        _mud.Add((p.X + 1.5 * Math.Cos(ahead), p.Y + 1.5 * Math.Sin(ahead)));
        Sank(p);
        _mapVersion++;
        _body.Clear();
        _bogged = (Now, p, 0, 0);
        return true;
    }

    /// <summary>
    /// The last word on a bank or a shoal that is not where the chart has it belongs to the own echo sounders. With too little water below any part of the hull
    /// everything else waits: the boat goes to the side with more water, and the place is closed on its map and told to the others.
    /// </summary>
    private bool KeepWater()
    {
        _waterNow = null;
        // The chart counts for a vehicle without sounders too. A diver on its way home at the surface went around a wreck over the bank, because nobody told its planner.
        if (_relief is not null && !_tellsWater && !Rolls && !_ability.PoweredLift && _ability.HalfHeightM > 0 && _config.Depths is not null)
        {
            _tellsWater = true;
            _body.WaterBelowM = (x, y) => _waterNow?.Invoke(x, y) ?? -ChartZ(x, y) - _ability.HalfHeightM - Math.Max(0, -_body.Position.Z);
        }
        if (_relief is null || _under.Count == 0 || !_body.HasEstimate || Submerged) return false;
        foreach (var k in _under.Where(k => Now - k.Value.At > 1.5).Select(k => k.Key).ToArray()) _under.Remove(k);
        double least = _under.Count == 0 ? double.PositiveInfinity : _under.Values.Min(k => k.UnderM);
        // Before a bank the water goes as fast as the boat comes nearer. What will be left when it has stopped counts; astern it takes 2.6 m from 1.5 m/s. Nothing brakes
        // it sideways but the water itself, and that takes much longer. A current goes on carrying it until the drives push it away from there.
        double heads = _body.YawDeg * Math.PI / 180, onward = _body.Velocity.X * Math.Cos(heads) + _body.Velocity.Y * Math.Sin(heads), aside = Math.Sqrt(Math.Max(0, Math.Pow(Flat(_body.Velocity), 2) - onward * onward));
        double carried = Math.Abs(_body.DriftMps.Y * Math.Cos(heads) - _body.DriftMps.X * Math.Sin(heads));
        double stops = 0.7 + 0.9 * Math.Abs(onward) + 3 * Math.Min(1, aside) + 4 * Math.Min(1, carried), then = _under.Count == 0 ? double.PositiveInfinity : _under.Values.Min(k => k.UnderM + Math.Min(0, k.Mps + 0.1) * stops);
        var p = _body.Position with { Z = 0 };
        Func<double, double, double>? water = null;
        if (least < 1.5 && _under.Count >= 4)
        {
            // Before a bank that lies at an angle the first to touch is a corner of the hull, and no sounder looks down there.
            water = WaterAround(p);
            double nearer = Math.Min(0, _under.Values.Min(k => k.Mps) + 0.1) * stops;
            double corner = Hull.Min(h => water(p.X + h.Share * _ability.RadiusM * Math.Cos(heads + h.BearingDeg * Math.PI / 180), p.Y + h.Share * _ability.RadiusM * Math.Sin(heads + h.BearingDeg * Math.PI / 180)));
            then = Math.Min(then, corner + nearer);
        }
        _waterNow = water;
        Drift();
        GiveRoom();
        if (_pushesOff is { } off)
        {
            if (Now - off.Since < 0.5 || Now - off.Since < 25 && _body.HasLeg && (least < 1.1 || Flat(off.To - p) > 3)) return true;
            _pushesOff = null;
            (_stepBegun, _travel) = (false, null);
            Note($"has {(double.IsFinite(least) ? $"{least:F1} m of" : "enough")} water below the keel again");
            return false;
        }
        if (least >= LeastWaterM && then >= 0.25) return false;
        // Which way it gets deeper, by what each side measures; where they agree, the chart decides.
        double x = 0, y = 0;
        foreach (var (bearing, k) in _under) { double a = (_body.YawDeg + bearing) * Math.PI / 180, w = Math.Min(3, k.UnderM); (x, y) = (x + w * Math.Cos(a), y + w * Math.Sin(a)); }
        double length = Math.Sqrt(x * x + y * y), best = double.NegativeInfinity;
        var to = p;
        bool? backwards = null;
        water ??= WaterAround(p);
        var met = Obstacles(p);
        foreach (double r in (double[])[8, 14, 20])
            for (int k = 0; k < 24; k++)
            {
                double c = Math.Cos(k * Math.PI / 12), s = Math.Sin(k * Math.PI / 12);
                var q = p + new Vec3(r * c, r * s, 0);
                if (!Ways().Free(q.X, q.Y)) continue;
                double value = (length < 0.1 ? 0 : 6 * (c * x + s * y) / length) + Math.Min(6, -ChartZ(q.X, q.Y)) - 0.25 * r;
                // A turn sweeps bow and stern over ground that the boat only wanted to leave. What the hull has below it on the way counts more than where the way ends.
                foreach (bool astern in (bool[])[false, true])
                    if (value + 12 * WaterOnTheWay(p, q, astern, water, met) is var all && all > best) (best, to, backwards) = (all, q, astern);
            }
        if (double.IsNegativeInfinity(best)) to = p + (length < 0.1 ? new Vec3(-Math.Cos(_body.YawDeg * Math.PI / 180), -Math.Sin(_body.YawDeg * Math.PI / 180), 0) : new Vec3(x / length, y / length, 0)) * 8;
        var shallow = _under.MinBy(k => k.Value.UnderM);
        double b = (_body.YawDeg + shallow.Key) * Math.PI / 180;
        Note($"only {least:F2} m of water below the keel{(least >= LeastWaterM ? $" and {then:F2} m before it stops" : "")} at ({p.X:F0},{p.Y:F0}): goes off to ({to.X:F0},{to.Y:F0})");
        // Too fast toward a bank says nothing about the place. Only water that is measured to be shallow closes it for the next try and for the others.
        if (least < LeastWaterM + 0.25) Notice("blocked", "surface", p.X + (_ability.RadiusM + 0.5) * Math.Cos(b), p.Y + (_ability.RadiusM + 0.5) * Math.Sin(b), 0.5);
        PushesOff++;
        // The same bank once more: then the chart is wrong by more than one place, and the boat stays farther off.
        if (_banks.Exists(o => Flat(o - p) < 8)) { _shut.Add((p.X + (_ability.RadiusM + 0.5) * Math.Cos(b), p.Y + (_ability.RadiusM + 0.5) * Math.Sin(b), _ability.RadiusM + 2.5)); _mapVersion++; }
        _banks.Add(p);
        _pushesOff = (Now, to);
        _legSpeed = null;
        double turn = Math.Abs(Norm(Math.Atan2(to.Y - p.Y, to.X - p.X) * 180 / Math.PI - _body.YawDeg));
        // Without a place on the map: a turn takes the hull farther toward the bank, and astern it stops at once.
        if (backwards ?? turn > 80) _body.Back("FleetEvade", [to], Math.Min(1.2, _ability.CruiseMps)); else _body.Escape(to, _ability.CruiseMps);
        return true;
    }

    /// <summary>
    /// The water below a place close by: the chart, set right by what the echo sounders measure at bow, stern and sides just now. A few metres off, the correction stays
    /// what it is there and does not grow on.
    /// </summary>
    private Func<double, double, double> WaterAround(Vec3 p)
    {
        double yaw = _body.YawDeg * Math.PI / 180, c = Math.Cos(yaw), s = Math.Sin(yaw), r = _ability.RadiusM, bias = 0, along = 0, across = 0;
        double Chart(double x, double y) => -ChartZ(x, y) - _ability.HalfHeightM;
        double? Off(double bearing)
        {
            if (!_under.TryGetValue(bearing, out var m)) return null;
            double a = yaw + bearing * Math.PI / 180, d = Math.Abs(bearing) is 0 or 180 ? BowShare * r : SideShare * r;
            return m.UnderM - Chart(p.X + d * Math.Cos(a), p.Y + d * Math.Sin(a));
        }
        var (bow, stern, left, right) = (Off(0), Off(180), Off(90), Off(-90));
        double[] known = [.. ((double?[])[bow, stern, left, right]).OfType<double>()];
        if (known.Length > 0) bias = known.Average();
        if (bow is { } b1 && stern is { } b2) along = (b1 - b2) / (2 * BowShare * r);
        if (left is { } l1 && right is { } l2) across = (l1 - l2) / (2 * SideShare * r);
        return (x, y) =>
        {
            double u = (x - p.X) * c + (y - p.Y) * s, v = -(x - p.X) * s + (y - p.Y) * c;
            return Chart(x, y) + bias + along * Math.Clamp(u, -4, 4) + across * Math.Clamp(v, -4, 4);
        };
    }

    /// <summary>The water below the keel by the echo sounders, close to a shoal. Everywhere else the chart says it.</summary>
    private Func<double, double, double>? _waterNow;
    private bool _tellsWater;

    /// <summary>What a boat must not meet on its way off a shoal: what it sees itself, what the chart shows up to the keel, and who tells where it is.</summary>
    private List<(Vec3 P, Vec3 V, double R)> Obstacles(Vec3 p)
    {
        var list = new List<(Vec3 P, Vec3 V, double R)>();
        foreach (var e in _echoes)
            if (e.Hits > 5 && Now - e.Last < 30) list.Add((e.P + (Flat(e.V) < 0.3 ? Vec3.Zero : e.V * Math.Min(10, Now - e.Last)), Flat(e.V) < 0.3 ? Vec3.Zero : e.V, e.R));
        foreach (var c in _config.Chart)
            if (c.TopZ - _riseM > -2 * _ability.HalfHeightM - 0.3) list.Add((new(c.X, c.Y, 0), Vec3.Zero, c.RadiusM));
        foreach (var (_, k) in _peers)
            if (Now - k.Track.AtSeconds < 15 && k.Track.Medium != "air" && k.Track.Position.Z > -3) list.Add((k.Track.At(Now), k.Track.Velocity, k.Track.RadiusM));
        list.RemoveAll(o => Flat(o.P - p) - o.R > 40);
        return list;
    }

    /// <summary>Bow and sides of a hull as shares of the circle around it. It is about one and a half times as long as wide.</summary>
    private const double BowShare = 0.85, SideShare = 0.53;
    private static readonly (double BearingDeg, double Share)[] Hull = [(0, BowShare), (180, BowShare), (90, SideShare), (-90, SideShare), (32, 1), (-32, 1), (148, 1), (-148, 1)];

    /// <summary>
    /// The water below the shallowest part of the hull in the next seconds, when it goes to a place ahead or astern from where it is now, with the way that it still has:
    /// the least of it and the mean, so that of two ways that begin at the same shoal the one that leaves it sooner is better. More than a metre is enough. It turns at
    /// some thirty degrees a second and pushes only as far as it points the right way. Something that it meets on the way counts like ground.
    /// </summary>
    private double WaterOnTheWay(Vec3 p, Vec3 to, bool astern, Func<double, double, double> water, List<(Vec3 P, Vec3 V, double R)> met)
    {
        const double dt = 0.5, turns = 28, gains = 0.4;
        double yaw = _body.YawDeg, most = Math.Min(1.2, _ability.CruiseMps), r = _ability.RadiusM, least = 1, sum = 0;
        int steps = 0;
        Vec3 v = _body.Velocity with { Z = 0 }, drift = _body.DriftMps;
        double Room(double t) { double d = double.PositiveInfinity; foreach (var o in met) d = Math.Min(d, Flat(o.P + o.V * t - p) - o.R - r); return d; }
        // Who lies close to something already only has to come no nearer.
        double wantedRoom = Math.Min(1, Room(0)), room = wantedRoom;
        for (double t = 0; t < 9; t += dt)
        {
            double wanted = Math.Atan2(to.Y - p.Y, to.X - p.X) * 180 / Math.PI + (astern ? 180 : 0), off = Norm(wanted - yaw);
            yaw += Math.Clamp(off, -turns * dt, turns * dt);
            double a = yaw * Math.PI / 180, push = (astern ? -1 : 1) * most * Math.Max(0, Math.Cos(off * Math.PI / 180));
            // Ahead and astern the drives change its way through the water. Sideways only the water does, little by little.
            var through = v - drift;
            double onward = through.X * Math.Cos(a) + through.Y * Math.Sin(a), aside = (-through.X * Math.Sin(a) + through.Y * Math.Cos(a)) * (1 - dt / 1.6);
            onward += Math.Clamp(push - onward, -gains * dt, gains * dt);
            v = drift + new Vec3(onward * Math.Cos(a) - aside * Math.Sin(a), onward * Math.Sin(a) + aside * Math.Cos(a), 0);
            p += v * dt;
            double now = double.PositiveInfinity;
            foreach (var (bearing, share) in Hull)
            {
                double q = a + bearing * Math.PI / 180;
                now = Math.Min(now, water(p.X + share * r * Math.Cos(q), p.Y + share * r * Math.Sin(q)));
            }
            least = Math.Min(least, now);
            (sum, steps) = (sum + Math.Min(1, now), steps + 1);
            room = Math.Min(room, Room(t + dt));
            if (Flat(to - p) < 2) break;
        }
        // Ground under the hull is worse than any detour.
        // A place beside an obstacle is no goal for the planner: it would not go there at all.
        bool occupied = met.Exists(o => Flat(o.P - to) - o.R - r < 1.5);
        return least + sum / steps - 5 * Math.Max(0, 0.3 - least) - 2.5 * (wantedRoom - room) - (occupied ? 1.5 : 0);
    }

    public int PushesOff { get; private set; }
    private readonly List<Vec3> _banks = [];

    private WayMap.Field To(double x, double y)
    {
        var map = Ways();
        var key = ((int)Math.Round(x / 2), (int)Math.Round(y / 2));
        if (_fields.TryGetValue(key, out var field)) return field;
        if (_fields.Count > 16) _fields.Clear();
        return _fields[key] = map.To(x, y, 24);
    }

    /// <summary>Seconds to a place at the speed that the ground or the water allows. Null without a way.</summary>
    private double? SecondsTo(Vec3 to, Vec3 from) => _ability.PoweredLift ? Flat(to - from) / Math.Max(0.1, _ability.CruiseMps) : To(to.X, to.Y).Seconds(from.X, from.Y);

    /// <summary>Highest ground on a line, for whoever flies over it.</summary>
    private double RidgeZ(Vec3 a, Vec3 b)
    {
        double length = Flat(b - a), top = Math.Max(ChartZ(a.X, a.Y), ChartZ(b.X, b.Y));
        for (double d = 0; d < length; d += 12) { var p = a + (b - a) * (d / length); top = Math.Max(top, ChartZ(p.X, p.Y)); }
        return Math.Max(0, top);
    }

    // ---- To judge a call ----

    private const double SurveyUpM = 45, HandOverNearM = 4.5;

    /// <summary>From how far a kit is handed over. A boat reaches farther with a boat hook and a line, and the shallow water before a bank asks for that.</summary>
    private double HandOverM => Rolls ? 9 : 10.5;
    /// <summary>The rule of the hand-over is 12 m. Less the errors of both places this is the farthest from which a boat can count on it.</summary>
    private double FarthestHandOverM => Rolls ? 9 : 11.3;
    /// <summary>A boat needs this much way to become slow before a bank that it does not know well.</summary>
    private const double SlowBeforeBankM = 25, BankMps = 0.9;

    private bool Busy => _work is { } w && (!w.Id.StartsWith("local:", StringComparison.Ordinal) || w.Id == "local:charge");

    /// <param name="battery">Energy that the judgement counts with. Null: what is stored, or what will be when the vehicle has taken energy.</param>
    private SupportOffer Judge(SupportCall c, bool now, double? battery = null)
    {
        double stored = battery ?? BatteryAheadWh;
        SupportOffer No(string reason) => new(c.CallId, c.Revision, _config.VehicleId, reason, 0, 0, 0, 0, 0, 0);
        bool Can(string what) => _ability.Capabilities.Contains(what);
        if (_emergency is not null) return No("LOCAL_" + _emergency);
        if (!_body.HasEstimate || !_body.KnowsPlace) return No("NO_POSITION");
        if (_recalled) return No("RECALLED");
        if (_bogged is not null) return No("BOGGED_DOWN");
        if (Blind) return No("SENSOR_LOST");
        if (_edgeSince is not null) return No("POSITION_UNCERTAIN");
        if (!double.IsFinite(c.X + c.Y + c.StdM + c.DeadlineS) || Math.Abs(c.X) > _config.AreaHalfM || Math.Abs(c.Y) > _config.AreaHalfM) return No("OUTSIDE_AREA");
        if (c.Kind switch { "sweep" => !Can("aerial-survey") && !Patrols, "search" or "scout" or "track" or "relay" => !Can("aerial-survey"), "deliver" => !Can("cargo"), "sound" => !Can("underwater-inspection"), "charge" => !CanCharge(), _ => true }) return No("CANNOT_" + c.Kind.ToUpperInvariant());
        // What can wait waits until the battery is worth a flight.
        if (_chargesAtHome && c.Kind != "return" && c.Urgency < 0.7 && _body.RemainingWh < 0.55 * _body.InitialWh) return No("CHARGING");
        if (c.Kind == "deliver" && _kits - (_work is { Kind: "deliver" } ? 1 : 0) - (_queued is { Call.Kind: "deliver" } ? 1 : 0) <= 0) return No("NO_KITS");
        // One work now and one after it. What is much more urgent may push the present one aside, but only when nothing was handed over halfway.
        double importance = 0, wait = 0;
        var from = _body.Position;
        if (Busy && !now)
        {
            var w = _work!;
            // A search that is left goes on later where it stopped, so not much is lost by it. Somebody in more danger also goes before whoever only waits for this vehicle.
            // Somebody who is being looked for already is not left for the next one who is hardly in more danger.
            if (w.Kind is "sweep" or "scout" && c.Urgency > w.Urgency + 0.15 || w.Kind == "search" && c.Urgency > w.Urgency + 0.25) importance = w.Urgency;
            // To look at an area without a call has time. Whoever is free now does it sooner than one who would do it afterwards.
            else if (c.Kind == "sweep") return No("BUSY");
            else if (_queued is { } next && next.Call.Urgency >= c.Urgency - 0.05) return No("BUSY");
            else if (OnTheWay(c)) wait = 0;
            else (wait, from) = (Math.Max(15, w.EndsAtS - Now), w.Target);
        }
        var at = new Vec3(c.X, c.Y, 0);
        double arrives, work, confidence = 1, back;
        if (_ability.PoweredLift)
        {
            double width = c.With is { } a ? Number(a, "width", 4 * c.StdM) : 4 * c.StdM, height = c.With is { } b ? Number(b, "height", 4 * c.StdM) : 4 * c.StdM, swath = 2 * SurveyHeight() * Math.Tan(33 * Math.PI / 180) * 0.9;
            var rest = RestOf(c);
            arrives = Flat((rest is { } begun ? begun[0] : at) - from) / _ability.CruiseMps + (Up < 1.5 ? 45 : 10);
            // It searches slower than it travels, a fifth of the time goes into the turns, and what may be somebody gets a second look.
            double pace = 0.8 * Math.Min(0.85 * _ability.CruiseMps, 0.13 * swath), looks = c.Kind == "search" ? 40 : 20;
            work = c.Kind switch
            {
                "sweep" or "search" when rest is { } r => r.Zip(r.Skip(1), (p, q) => Flat(q - p)).Sum() / pace + looks,
                "search" when WayOf(c) is { Length: >= 2 } line => 2 * line.Zip(line.Skip(1), (p, q) => Flat(q - p)).Sum() / pace + looks,
                "sweep" or "search" => Math.Max(1, Math.Ceiling((Math.Min(width, height) - swath * 0.3) / swath)) * (Math.Max(width, height) + swath) / pace + looks,
                "scout" => WayOf(c).Zip(WayOf(c).Skip(1), (p, q) => Flat(q - p)).Sum() / _ability.CruiseMps + 10,
                "track" or "relay" => 240, _ => 60
            };
            back = Flat(at - new Vec3(_config.Home.X, _config.Home.Y, 0)) / _ability.CruiseMps + 65;
            if (_visibilityM is { } sight) confidence = Math.Clamp(sight / 900, 0.2, 1);
        }
        else if (c.Kind == "deliver")
        {
            // The place is only known so well. How much of where the person may be can this vehicle get near to?
            var stream = WayOf(c);
            // Whoever drifts passes a place on the bank in a few seconds. Ten seconds beside each other need somebody who can go along.
            if (Rolls && stream.Length >= 2) return No("CANNOT_FOLLOW_ON_WATER");
            var (share, nearest) = stream.Length >= 2 ? ReachLine(stream, from) : Reach(at, c.StdM);
            // The map asks for the middles of its cells. Below a steep bank the only place lies between them, and the boat finds it there when it arrives; so it counts here too.
            if ((share < 0.25 || nearest is null) && !Rolls && stream.Length < 2 && c.StdM < 4 && BerthBeside(at) is { } berth && Ways().NearestFree(berth.X, berth.Y, 6) is { } cell) (share, nearest) = (Math.Max(share, 0.5), new(cell.X, cell.Y, 0));
            if (nearest is not { } goal || share < 0.25 || stream.Length < 2 && c.StdM < 4 && BerthBeside(at) is null) return No("NO_WAY");
            if (SecondsTo(goal, from) is not { } way || SecondsTo(goal, new(_config.Home.X, _config.Home.Y, 0)) is not { } home) return No("NO_WAY");
            (arrives, work, back, confidence) = (way * 1.15, 40 + Math.Max(0, c.StdM - 10) * 4, home * 1.15, share);
        }
        else if (c.Kind == "charge") return JudgeCharge(c, from, wait, importance);
        else if (c.Kind == "sweep")
        {
            var cover = CoverOf(c);
            if (cover.Finished) return No("SEEN_WHAT_IT_CAN");
            var (near, share, all) = Patrol(cover, from);
            if (near is not { } begin || share < 0.15 || SecondsTo(at, new(_config.Home.X, _config.Home.Y, 0)) is null && SecondsTo(begin, new(_config.Home.X, _config.Home.Y, 0)) is null) return No("NO_WAY");
            (arrives, work, back, confidence) = ((SecondsTo(begin, from) ?? 0) * 1.15, Math.Min(MostPatrolS, 40 + all * share * 100 / PatrolLaneM / PatrolMps), (SecondsTo(begin, new(_config.Home.X, _config.Home.Y, 0)) ?? 0) * 1.15 + 60, share);
        }
        else // sound
        {
            double half = c.With is { } q ? Number(q, "half", 40) : 40;
            if (SecondsTo(at, from) is not { } way || SecondsTo(at, new(_config.Home.X, _config.Home.Y, 0)) is not { } home) return No("NO_WAY");
            (arrives, work, back) = (way * 1.2, 2 * half * 1.6 / 0.45 + 60, home * 1.2);
        }
        // On a deck the time until then costs nothing.
        double busy = _docking is { Phase: not "Ask" } ? 0 : Math.Max(0, wait);
        double wh = Energy.Way((arrives + back) * Math.Max(0.1, _ability.CruiseMps), work + busy, RatesAct).EnergyWh;
        wh = Math.Max(wh, (arrives + back + work + busy) * Math.Max(Energy.MeasuredMovingW, Energy.NominalMovingW) * (_ability.PoweredLift ? 1 : 0.8) / 3600);
        if (LossWhPerS() > 0) return No("BATTERY_FAILING");
        double left = stored - wh - WaitAtHomeWh - ReserveWh;
        // Whoever still carries something keeps enough to bring it to somebody.
        if (c.Kind == "sweep" && !_ability.PoweredLift && _kits > 0) left -= 0.2 * _body.InitialWh;
        if (left < 0 && _ability.PoweredLift && c.Kind is "search" or "sweep")
        {
            // Not enough for all of it. A good part is worth the flight: what is left stays known and is done later or by somebody else.
            double perS = Math.Max(Energy.MeasuredMovingW, Energy.NominalMovingW) / 3600, seconds = work + left / perS;
            // From the charger half a search costs the same way out and back as a whole one. A little more patience, and it can be finished.
            if (_chargesAtHome && _body.RemainingWh < 0.9 * _body.InitialWh) return No($"CHARGES_FOR_IT_{N(stored, "0")}_NEEDS_{N(wh + WaitAtHomeWh + ReserveWh, "0")}");
            if (seconds > 60 && seconds > 0.35 * work) { confidence *= seconds / work; wh += left; (work, left) = (seconds, 0); }
        }
        if (left < 0)
        {
            if (_ability.PoweredLift && c.Kind is "search" or "sweep" or "scout" && (_missed is not { } before || Now - before.HeardS > 60 || c.Urgency >= before.Urgency)) _missed = (at, c.Urgency, wh + WaitAtHomeWh + ReserveWh, Now);
            return No($"ENERGY_{N(stored, "0")}_NEEDS_{N(wh + WaitAtHomeWh + ReserveWh, "0")}");
        }
        // To pass words on or to keep somebody in sight has no end of its own. There the deadline says until when it is worth beginning.
        if (Now + wait + arrives + (c.Kind is "relay" or "track" ? 0 : work) > c.DeadlineS) return No("TOO_LATE");
        return new(c.CallId, c.Revision, _config.VehicleId, "", Math.Round(wait + arrives), Math.Round(work), Math.Round(wh, 1), Math.Round(left, 1), Math.Round(importance, 2), Math.Round(confidence, 2));
    }

    private static double Number(Dictionary<string, string> d, string key, double otherwise) => double.TryParse(d.GetValueOrDefault(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : otherwise;

    private static Vec3[] WayOf(SupportCall c) => Points(c.With?.GetValueOrDefault("way"));
    private static Vec3[] Points(string? text) => [.. (text ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split(','))
        .Where(p => p.Length == 2).Select(p => new Vec3(double.Parse(p[0], CultureInfo.InvariantCulture), double.Parse(p[1], CultureInfo.InvariantCulture), 0))];

    /// <summary>Which share of the places where somebody may be lies within reach of a hand-over, and the best place to begin at.</summary>
    private (double Share, Vec3? Nearest) Reach(Vec3 at, double std)
    {
        var home = To(_config.Home.X, _config.Home.Y);
        const int samples = 48;
        int near = 0;
        for (int i = 0; i < samples; i++)
        {
            double r = std * Math.Sqrt(-2 * Math.Log(1 - (i + 0.5) / samples)), a = i * 2.399963;
            var p = at + new Vec3(r * Math.Cos(a), r * Math.Sin(a), 0);
            if (Access(p, HandOverM) is not null) near++;
        }
        var first = Access(at, Math.Max(HandOverM, 2 * std));
        return ((double)near / samples, first);

        Vec3? Access(Vec3 p, double within) => home.Nearest(p.X, p.Y, within) is { } q ? new Vec3(q.X, q.Y, 0) : null;
    }

    /// <summary>The same for somebody who drifts along a line: how much of it can be reached, and its nearest place.</summary>
    private (double Share, Vec3? Nearest) ReachLine(Vec3[] line, Vec3 from)
    {
        int open = 0;
        (double S, Vec3? P) best = (double.PositiveInfinity, null);
        foreach (var q in line)
        {
            if (Ways().NearestFree(q.X, q.Y, 30) is not { } free || SecondsTo(new(free.X, free.Y, 0), from) is not { } s) continue;
            open++;
            if (s < best.S) best = (s, new(free.X, free.Y, 0));
        }
        return ((double)open / line.Length, best.P);
    }

    private void Offer(SupportCall c)
    {
        // The station alone sends in the first two groups.
        if (c.Caller != _config.GroundId && !Negotiates || c.Caller == _config.VehicleId) return;
        if (_over.GetValueOrDefault(c.CallId) >= c.Revision) return;
        var o = Judge(c, false);
        // Whoever can never do such work stays silent; the air is for those who can.
        if (o.Reason.StartsWith("CANNOT_", StringComparison.Ordinal)) return;
        Note(o.Possible ? $"offers {c.CallId} to {c.Caller}: {o.ArrivesInS:F0} s, {o.EnergyWh:F0} Wh" : $"declines {c.CallId}: {o.Reason}");
        Send(c.Caller, o, MessagePriority.High);
    }

    private void Take(SupportAward a)
    {
        var c = a.Call;
        void Answer(string reason) => Send(c.Caller, new SupportAnswer(c.CallId, c.Revision, _config.VehicleId, reason.Length == 0, reason), MessagePriority.High);
        if (_work is { } w && w.Id == c.CallId)
        {
            if (c.Revision < w.Revision) return;
            bool again = a.UntilS == w.UntilS && c.Revision == w.Revision; // The same award once more: the answer has not arrived.
            (w.Revision, w.UntilS, w.Urgency, w.Call) = (c.Revision, a.UntilS, c.Urgency, c);
            if (w.Kind == "deliver" && Flat(new Vec3(c.X, c.Y, 0) - w.Target) > 6) (w.Target, w.TargetStdM) = (new(c.X, c.Y, 0), Math.Max(1, c.StdM));
            if (!w.Answered || again) { w.Answered = true; Answer(""); }
            return;
        }
        if (_queued is { } q && q.Call.CallId == c.CallId) { if (c.Revision >= q.Call.Revision) { _queued = (c, a.UntilS); Answer(""); } return; }
        if (c.Revision <= _over.GetValueOrDefault(c.CallId)) { Answer("STALE_REVISION"); return; }
        if (c.Kind == "return" && _docking is { OnDeck: true } docked)
        {
            // It stands in the clamps of a boat. First the clamps have to open.
            _recallAfter = (c, a.UntilS);
            docked.Leave = "RECALLED";
            if (_queued is { } given) Give(given.Call, "RECALLED");
            _queued = null;
            Answer("");
            return;
        }
        if (c.Kind == "return" && _recallAfter is null && (AtThePerson() && TimeToFinish(c) is > 20 and var spare ? Math.Min(MostFinishS, spare) : TimeForBoth(c)) is { } time)
        {
            // The kit is on board, and somebody waits for it. When the hand-over and the way home from there both have their time, they get it first.
            (_recallAfter, _recallBy, _recalled) = ((c, a.UntilS), Now + time, true);
            if (_queued is { } later) Give(later.Call, "RECALLED");
            _queued = null;
            Note($"finishes {_work!.Id} before it goes home, for {N(_recallBy - Now, "0")} s at most");
            Answer("");
            return;
        }
        if (c.Kind == "return" && _recallAfter is not null) { _recallAfter = (c, a.UntilS); Answer(""); return; }
        if (c.Kind == "return") { Drop("RECALLED"); if (_queued is { } lost) Give(lost.Call, "RECALLED"); _queued = null; Answer(""); Start(c, a.UntilS); return; }
        var o = Judge(c, false);
        if (!o.Possible) { Answer(o.Reason); return; }
        if (Busy && o.OwnImportance <= 0 && OnTheWay(c))
        {
            // Hardly any way round: this one first, and then on to the present one. That stays the work of this vehicle.
            var present = _work!;
            _queued = (present.Call!, present.UntilS);
            Note($"takes {c.CallId} on the way to {present.Id}");
            Answer("");
            Say(present.Call!, SupportState.Assigned, "AFTER_" + c.CallId, present.EndsAtS - Now + o.ArrivesInS + o.WorkS);
            Start(c, a.UntilS);
            return;
        }
        if (Busy && o.OwnImportance <= 0) { if (_queued is { } later) { _over[later.Call.CallId] = later.Call.Revision; Give(later.Call, "LEFT_FOR_" + c.CallId); } _queued = (c, a.UntilS); Answer(""); Say(c, SupportState.Assigned, "AFTER_" + _work!.Id, o.ArrivesInS); return; }
        Drop("LEFT_FOR_" + c.CallId);
        Answer("");
        Start(c, a.UntilS);
    }

    /// <summary>Somebody who waits so near to the present way that it is better for both together to stop there first.</summary>
    private bool OnTheWay(SupportCall c)
    {
        if (c.Kind != "deliver" || c.StdM > 12 || _queued is not null || _work is not { Kind: "deliver", AtPlaceS: null, Call: not null } w) return false;
        var home = To(_config.Home.X, _config.Home.Y);
        Vec3? Near(Vec3 p, double within) => home.Nearest(p.X, p.Y, within) is { } q ? new Vec3(q.X, q.Y, 0) : null;
        if (Near(new(c.X, c.Y, 0), HandOverM) is not { } stop || Near(w.Target, Math.Max(HandOverM, 2 * w.TargetStdM)) is not { } goal) return false;
        if (SecondsTo(stop, _body.Position) is not { } there || SecondsTo(goal, stop) is not { } on || SecondsTo(goal, _body.Position) is not { } straight) return false;
        double later = 1.15 * (there + on - straight) + 45;
        if (later <= MostDetourS) return true;
        // Farther round: only when the present one still gets their kit in time, and when all of the waiting together, each by its urgency, becomes clearly less.
        double saved = 1.15 * (straight + on - there) + 45;
        return Now + 1.15 * (there + on) + 85 < w.Call!.DeadlineS && w.TargetStdM < 60 && later * w.Urgency < 0.6 * saved * c.Urgency;
    }

    private const double MostDetourS = 180, MostFinishS = 120;
    /// <summary>Seconds of way that one m/s of current toward the bank is worth.</summary>
    private const double SetAshoreS = 120;
    private double _recallBy;

    /// <summary>It carries a kit to somebody who is seen, or stands so near to a well known place that it is there within a minute and a half.</summary>
    private bool AtThePerson() => _kits > 0 && _work is { Kind: "deliver" } w && (Activity is "Approach" or "HandOver" ||
        w.TargetStdM < 12 && Flat(w.Target - _body.Position) < 60 && SecondsTo(w.Target, _body.Position) is < 90);

    /// <summary>Seconds until the present delivery has to be over so that the vehicle is still home in time from there. Null when the way there, the hand-over and the way home do not fit.</summary>
    private double? TimeForBoth(SupportCall home)
    {
        if (_kits == 0 || _work is not { Kind: "deliver" } w || w.TargetStdM >= 12 || !Rolls && WayOf(w.Call!).Length >= 2) return null;
        if (To(_config.Home.X, _config.Home.Y) is not { } back || back.Nearest(w.Target.X, w.Target.Y, HandOverM) is not { } stop || back.Seconds(stop.X, stop.Y) is not { } on
            || SecondsTo(new(stop.X, stop.Y, 0), _body.Position) is not { } there) return null;
        double until = home.DeadlineS - Now - 1.1 * on - 30;
        return 1.15 * there + 45 <= until ? until : null;
    }

    /// <summary>Seconds that are left after the way home, with a tenth more for the way and half a minute for the end of it.</summary>
    private double TimeToFinish(SupportCall home) => home.DeadlineS - Now - 1.1 * (To(_config.Home.X, _config.Home.Y).Seconds(_body.Position.X, _body.Position.Y) ?? double.PositiveInfinity) - 30;

    private void Drop(string why) { if (Busy) EndWork("Cancelled", why); }

    private void CalledOff(SupportCancel c)
    {
        _over[c.CallId] = Math.Max(_over.GetValueOrDefault(c.CallId), c.Revision);
        if (_queued is { } q && q.Call.CallId == c.CallId && c.Revision >= q.Call.Revision) _queued = null;
        if (_work is { } w && w.Id == c.CallId && c.Revision >= w.Revision) EndWork("Cancelled", "CALLED_OFF " + c.Reason);
    }

    private void Give(SupportCall c, string why) => Send(c.Caller, new SupportUpdate(c.CallId, c.Revision, _config.VehicleId, SupportState.Cancelled, Math.Round(Now, 1), 0, 0, why), MessagePriority.High);
    private void Say(SupportCall c, SupportState state, string reason, double arrives) => Send(c.Caller, new SupportUpdate(c.CallId, c.Revision, _config.VehicleId, state, Math.Round(Now, 1), Math.Round(Progress, 2), Math.Round(arrives), reason), MessagePriority.Normal);

    // ---- To do it ----

    private void Start(SupportCall c, double until)
    {
        var o = Judge(c, true);
        _work = new()
        {
            Id = c.CallId, Kind = c.Kind, Revision = c.Revision, AcceptedS = Now, LastReportS = Now, Target = new(c.X, c.Y, c.Z), TargetStdM = Math.Max(1, c.StdM), Caller = c.Caller, UntilS = until,
            Urgency = c.Urgency, EndsAtS = Now + (o.Possible ? o.ArrivesInS + o.WorkS : 120), Call = c, Answered = true
        };
        _steps.Clear();
        (_stepBegun, _stepDone, _travel, _idleSince) = (false, 0, null, -1);
        _orders.Clear();
        switch (c.Kind)
        {
            case "sweep" when !_ability.PoweredLift: PlanPatrol(c); break;
            case "sweep" or "search": PlanSearch(c); break;
            case "deliver": PlanDelivery(); break;
            case "scout": PlanScout(c); break;
            case "track": PlanTrack(); break;
            case "relay": PlanRelay(); break;
            case "sound": PlanSounding(c); break;
            case "charge": PlanCharge(c); break;
            case "return": _recalled = true; PlanWayHome(); break;
        }
        ReportWork("Active", c.Kind);
    }

    /// <summary>The end of a support goes to the one who asked, until that one confirms it.</summary>
    private void EndSupport(Work w, string outcome, string reason, Dictionary<string, string>? result)
    {
        _post = null; // Where it waits now is chosen anew.
        if (w.Id == "local:charge") { if (outcome == "Completed") CloseDocking(); else LeaveDocking(reason); }
        if (w.Kind == "charge") CloseCarrying(outcome);
        KeepRest(w);
        Note($"task {w.Id} ended: {outcome} {reason}");
        _orders.Clear();
        _travel = null;
        if (!w.Id.StartsWith("local:", StringComparison.Ordinal))
        {
            _over[w.Id] = Math.Max(_over.GetValueOrDefault(w.Id), w.Revision);
            var state = outcome == "Completed" ? SupportState.Completed : outcome == "Cancelled" ? SupportState.Cancelled : SupportState.Failed;
            var u = new SupportUpdate(w.Id, w.Revision, _config.VehicleId, state, Math.Round(Now, 1), outcome == "Completed" ? 1 : Math.Round(Progress, 2), 0, reason) { Result = result };
            Send(w.Caller, u, MessagePriority.High);
            _ends.RemoveAll(e => e.Update.CallId == w.Id);
            _ends.Add((w.Caller, u, Now, 0));
        }
        if (_desk is not null) foreach (var own in _desk.Cases.Where(c => c.IsOpen && c.Call.With?.GetValueOrDefault("for") == w.Id).ToArray()) _desk.Cancel(Now, own, "NOT_NEEDED");
        _work = null;
        _steps.Clear();
        _legSpeed = null;
        Activity = "Ready";
        if (_body.HasEstimate) Rest();
        if (_recallAfter is { } recall && w.Id == "local:charge") { _recallAfter = null; Start(recall.Call, recall.UntilS); }
    }

    /// <summary>Five times a second: leases, the next work, own calls, and home when nobody needs the vehicle.</summary>
    private void TickRelief()
    {
        if (_ability.PoweredLift && _docking is not { Phase: not ("Ask" or "Go") }) _body.GroundZ = Up < 25 && Flat(_body.Position - new Vec3(_config.Home.X, _config.Home.Y, 0)) < 12 ? Floor : ChartZ(_body.Position.X, _body.Position.Y);
        if (_relief is null) return;
        if (_work is { } w && !w.Id.StartsWith("local:", StringComparison.Ordinal) && w.Kind != "return" && Now > w.UntilS) EndWork("Cancelled", "LEASE_ENDED");
        if (_recallAfter is { } home && _work is not { Id: "local:charge" } && _docking is not { OnDeck: true } && (_work is not { Kind: "deliver" } || Now > _recallBy)) { _recallAfter = null; Drop("RECALLED"); Start(home.Call, home.UntilS); return; }
        // A call for energy belongs to one meeting. When that is over nobody may take the call again: a boat left its search five times for a guest that was long gone.
        if (_desk is not null)
            foreach (var over in _desk.Cases.Where(c => c.IsOpen && c.Call.Kind == "charge" && (c.Call.CallId != _docking?.Process.CallId ? !c.IsHeld || Now - _lastDockingAt > 10 : _docking.Phase != "Ask" && !c.IsHeld)).ToArray())
                _desk.Cancel(Now, over, "MEETING_IS_OVER");
        if (_queued is { } old && Now > old.UntilS) { _over[old.Call.CallId] = old.Call.Revision; _queued = null; }
        bool comesDown = _ability.PoweredLift && _work is { Kind: "local" } && Up is > 0.3 and < 7 && Activity.StartsWith("L", StringComparison.Ordinal);
        if (!Busy && _queued is { } next && !comesDown && _body.HasEstimate)
        {
            _queued = null;
            if (Now > next.UntilS) return;
            var o = Judge(next.Call, true);
            if (o.Possible) Start(next.Call, next.UntilS);
            else { _over[next.Call.CallId] = next.Call.Revision; Give(next.Call, o.Reason); }
        }
        if (_queued is { } waiting && Every("queued", 20)) Say(waiting.Call, SupportState.Assigned, "AFTER_" + _work?.Id, Math.Max(15, (_work?.EndsAtS ?? Now) - Now));
        for (int i = 0; i < _ends.Count; i++)
            if (Now - _ends[i].At > 9 + 3 * _ends[i].Times)
            {
                Send(_ends[i].To, _ends[i].Update, MessagePriority.High);
                _ends[i] = (_ends[i].To, _ends[i].Update, Now, _ends[i].Times + 1);
                if (_ends[i].Times > 40) _ends.RemoveAt(i);
                break;
            }
        // Who has nothing to do goes back: there it is safe, in the middle of everything, and can take supplies and energy.
        if (!_ability.PoweredLift && _work is null && _queued is null && !AtHome && _body.KnowsPlace)
        {
            if (_waitsSince < 0) _waitsSince = Now;
            if (Now - _waitsSince > 90) { _waitsSince = -1; Note("nothing to do: goes back to its place"); GoHome(); }
        }
        else _waitsSince = -1;
        StayDown();
        ChargeAtHome();
        // The air costs an aircraft its battery. It waits on the ground.
        if (_ability.PoweredLift && _work is null && Up > 1.5)
        {
            if (_idleSince < 0) _idleSince = Now;
            if (Now - _idleSince > 12 && _docking is null) { _idleSince = -1; Note("nothing to do: waits on the ground"); GoHome(); }
        }
        else _idleSince = -1;
        FindBlocks();
        if (_desk is null) return;
        AskForSupport();
        AskForEnergy();
        _desk.Tick(Now);
        foreach (var (to, message) in _desk.Drain()) Send(to, message, message is SupportCall ? MessagePriority.Normal : MessagePriority.High);
    }

    // ---- To go somewhere ----

    private enum Going { OnTheWay, There, NoWay }
    private (string Name, Vec3 Goal, Vec3 Real, int Version, double Since)? _travel;
    private (double At, Vec3 P)? _moved;
    private Vec3[] _way = [];
    private double _lookedAt = double.NegativeInfinity;
    private int _stuck;
    private double _stuckOutAt = double.NegativeInfinity;

    /// <summary>
    /// One look at the way to a place, called again and again until the vehicle is there. The way is found anew when the map has changed or the task authority
    /// dropped the leg. Somebody who does not get on although he drives closes the place before him on his own map and looks for another way.
    /// </summary>
    private Going Travel(string name, Vec3 goal, double tolerance, double? speed = null)
    {
        if (!_body.KnowsPlace) return Going.OnTheWay;
        var p = _body.Position;
        string leg = "Fleet" + name;
        if (_travel is { } t && t.Name == name && Flat(t.Goal - goal) < 1 && t.Version == _mapVersion)
        {
            if (Flat(t.Real - p) <= tolerance) { _travel = null; return Going.There; }
            if (_body.HasLeg && _body.LegName == leg)
            {
                if (_moved is not { } m || Flat(m.P - p) > 2.5) _moved = (Now, p);
                else if (Now - m.At > 25)
                {
                    _moved = null;
                    double yaw = _body.YawDeg * Math.PI / 180;
                    Note($"does not get on at ({p.X:F0},{p.Y:F0}): looks for another way");
                    if (++_stuck > 5) { (_stuck, _travel, _stuckOutAt) = (0, null, Now); return Going.NoWay; }
                    double ahead = _ability.RadiusM + 3;
                    // The planner stops at once when something stands on the very place where the way ends. Then that place is closed, not the one ahead.
                    var there = _travel!.Value.Real;
                    if (_echoes.Find(e => e.Hits > 5 && Flat(e.V) < 0.4 && Flat(e.P - there) < e.R + _ability.RadiusM + 2) is { } stands && Flat(there - p) > ahead + 3) _shut.Add((stands.P.X, stands.P.Y, stands.R + _ability.RadiusM + 2));
                    else _shut.Add((p.X + ahead * Math.Cos(yaw), p.Y + ahead * Math.Sin(yaw), 2.5));
                    _mapVersion++;
                }
                // Wind, current or a slope may carry it off its way. From there the straight line to the next corner may lead over a shoal or down a bank.
                if (Now - _lookedAt < 1.5 || !Strayed(p)) return Going.OnTheWay;
                _lookedAt = Now;
            }
            else
            if (Now - t.Since < 1.5) return Going.OnTheWay;
        }
        var field = To(goal.X, goal.Y);
        if (field.Path(p.X, p.Y) is not { } path) { _travel = null; return Going.NoWay; }
        double z = Rolls ? p.Z : _ability.ControlsHeight ? goal.Z : 0;
        var end = path[^1];
        if (_travel is null || _travel.Value.Name != name) (_stuck, _moved) = (0, null);
        _travel = (name, goal, new(end.X, end.Y, z), _mapVersion, Now);
        if (Flat(_travel.Value.Real - p) <= tolerance) { _travel = null; return Going.There; }
        _legSpeed = speed;
        _way = [p, .. path.Select(q => new Vec3(q.X, q.Y, z))];
        // The corners of the way matter also where the end does not.
        _body.Go(leg, _way[1..], Math.Clamp(tolerance * 0.7, 1, Rolls ? 1.3 : 3), speed, false);
        return Going.OnTheWay;
    }

    /// <summary>Too far from every part of the planned way, or without a free line to the next corner.</summary>
    private bool Strayed(Vec3 p)
    {
        double least = double.PositiveInfinity;
        for (int i = 0; i + 1 < _way.Length; i++)
        {
            Vec3 a = _way[i], b = _way[i + 1];
            double dx = b.X - a.X, dy = b.Y - a.Y, l2 = dx * dx + dy * dy, u = l2 < 1e-6 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l2, 0, 1);
            least = Math.Min(least, Math.Sqrt(Math.Pow(a.X + u * dx - p.X, 2) + Math.Pow(a.Y + u * dy - p.Y, 2)));
        }
        if (least > (Rolls ? 2.5 : 7)) return true;
        var map = Ways();
        return least > 1.5 && _body.RemainingRoute is { Count: > 0 } rest && map.Free(p.X, p.Y) && !map.FreeLine(p.X, p.Y, rest[0].X, rest[0].Y);
    }

    /// <summary>Something that lies still is where the water carries the vehicle in the next seconds.</summary>
    private bool CarriedOnto(double seconds)
    {
        var here = _body.Position;
        bool Near(Vec3 v, Vec3 at, double r)
        {
            double vv = v.X * v.X + v.Y * v.Y, dx = at.X - here.X, dy = at.Y - here.Y, t = vv < 1e-4 ? 0 : Math.Clamp((dx * v.X + dy * v.Y) / vv, 0, seconds);
            return vv >= 1e-4 && dx * v.X + dy * v.Y > 0 && Math.Sqrt(Math.Pow(dx - v.X * t, 2) + Math.Pow(dy - v.Y * t, 2)) < r + _ability.RadiusM + 2;
        }
        bool Hits(Vec3 at, double r) => Near(_body.DriftMps, at, r) || Near(_body.Velocity, at, r);
        return _config.Chart.Any(c => c.TopZ > -_ability.HalfHeightM - 1 && c.BottomZ < 1 && Hits(new(c.X, c.Y, 0), c.RadiusM)) ||
            _echoes.Any(e => e.Explained is null && IsFixed(e) && Hits(e.P, e.R));
    }

    /// <summary>Stands still: brakes on wheels, a held place on the water.</summary>
    private void Stay(string name)
    {
        if (Rolls) { if (_body.HasLeg) _body.Clear(); }
        else if (_body.LegName != "Fleet" + name || !_body.HasLeg) _body.Hold("Fleet" + name, _body.Position with { Z = _ability.ControlsHeight ? _body.Position.Z : 0 });
    }

    private void PlanWayHome()
    {
        var home = new Vec3(_config.Home.X, _config.Home.Y, _config.Home.Z);
        if (_ability.PoweredLift) { PlanReturn(home); return; }
        double z = _ability.ControlsHeight ? -0.15 : 0, since = double.NaN;
        if (_ability.ControlsHeight && _body.Position.Z < -0.6) _steps.Add(Height("Surface", () => -0.12, 240));
        _steps.Add(new("WayHome", () => since = double.NaN, () =>
        {
            var went = Travel("WayHome", home with { Z = z }, 4);
            if (went != Going.NoWay) { since = double.NaN; return went == Going.There; }
            if (double.IsNaN(since)) { since = Now; Note("no way home on the map: waits and looks again"); }
            Stay("Wait");
            // Closures that only this vehicle assumed may be wrong. Without them it tries again.
            if (Now - since > 40) { since = Now; _shut.Clear(); _mapVersion++; }
            return false;
        }, 3000, false));
        _steps.Add(new("SettleHome", () => Stay("Settle"), () => _body.KnowsPlace && _body.Velocity.Length < 0.4 && Now - _stepStart > 3, 60, false));
        _steps.Add(new("Home", () => EndWork("Completed", "AT_HOME"), () => true));
    }

    /// <summary>A place to wait at: with water all around, so that no current sets it on a bank while it has nothing to do.</summary>
    private Vec3 Berth(Vec3 p)
    {
        var map = Ways();
        var here = To(p.X, p.Y);
        for (double r = 0; r <= 70; r += 5)
            for (int k = 0; k < (r == 0 ? 1 : 16); k++)
            {
                double x = p.X + r * Math.Cos(k * Math.PI / 8), y = p.Y + r * Math.Sin(k * Math.PI / 8);
                if (map.Free(x, y) && here.Seconds(x, y) is not null && Enumerable.Range(0, 8).All(q => map.Free(x + 12 * Math.Cos(q * Math.PI / 4), y + 12 * Math.Sin(q * Math.PI / 4)))) return new(x, y, p.Z);
            }
        return p;
    }

    // ---- To hand supplies over ----

    /// <summary>Open water behind a stop, from where the vehicle comes up to it with its bow at a place.</summary>
    private Vec3? RunUp(Vec3 stop, Vec3 at)
    {
        double d = Flat(stop - at);
        if (d < 0.5) return null;
        double east = (stop.X - at.X) / d, north = (stop.Y - at.Y) / d;
        for (double back = RunUpM; back >= 8; back -= 3)
            if (Enumerable.Range(1, (int)(back / 2)).All(k => Ways().Free(stop.X + 2 * k * east, stop.Y + 2 * k * north))) return new(stop.X + back * east, stop.Y + back * north, 0);
        return null;
    }

    /// <summary>Not the one who is looked for: somebody who has got supplies, or who belongs to another call.</summary>
    private Func<PersonTracker.Person, bool> NotTaken(SupportCall? c)
    {
        var known = Points(c?.With?.GetValueOrDefault("known"));
        return p => !p.Supplied && !known.Any(k => p.At(Now) is var a && Math.Pow(a.X - k.X, 2) + Math.Pow(a.Y - k.Y, 2) < Math.Pow(8 + 2 * Math.Min(6, p.StdAt(Now)), 2));
    }

    private PersonTracker.Person? Sought(Work w) => w.Call is { } c && WayOf(c).Length >= 2
        ? _persons.Latest(w.Target.X, w.Target.Y, Math.Max(35, 2.5 * w.TargetStdM + 15), Now, 0.8, NotTaken(c))
        : _persons.Near(w.Target.X, w.Target.Y, Math.Max(22, 2.5 * w.TargetStdM + 15), Now, 0.8, NotTaken(w.Call));

    /// <summary>
    /// Goes to where somebody is said to be, looks with its own camera, and hands a kit over only to somebody whom it saw itself. A call that is wrong ends with
    /// "nothing" when the vehicle has looked at nearly all of the places in question, and with "inconclusive" when it could not.
    /// </summary>
    private void PlanDelivery()
    {
        var w = _work!;
        string state = "Going";
        double since = Now, still = double.NaN;
        int spots = 0, tries = 0, kits = _kits, rounds = 0, relooks = 0;
        // Places on the line of the river that were looked at. The line itself changes with every word of the station.
        var passed = new List<(Vec3 P, double At)>();
        double lost = double.NaN;
        int faced = 0;
        Vec3? spot = null, stand = null, ahead = null, runUp = null;
        bool began = false;
        void Enter(string next, string activity) { (state, since) = (next, Now); if (Activity != activity) { Activity = activity; ReportWork("Active", activity); } }
        bool Fail(string reason, string? verdict = null)
        {
            EndWork("Failed", reason, new() { ["verdict"] = verdict ?? "inconclusive", ["unseen"] = N(w.Absence is { } a ? Math.Exp(a.LogRatio(w.TargetStdM)) : 1) });
            return true;
        }
        bool Tick()
        {
            if (!_body.KnowsPlace) return false;
            var p = _body.Position;
            var person = Sought(w);
            // What a camera shows from far away is worth going to. Somebody gets a kit whom the own camera has shown from close by.
            bool spotted = person is not null && person.OddsOf(NearCamera) >= 2.2, seen = spotted && _shownNear.Contains(person!.Id);
            // From close by it shows what is there. A thing that only looked like somebody from the air is nobody.
            if (person is not null && !spotted && person.OddsOf(NearCamera) < -2.2 && person.LogOdds < PersonTracker.Likely) return Fail("NOBODY_THERE", "nothing");
            var aim = person is { } q && (seen || q.LogOdds >= PersonTracker.Likely) ? new Vec3(q.At(Now).X, q.At(Now).Y, 0) : w.Target with { Z = 0 };
            double std = person is not null && aim != w.Target ? Math.Max(1, person.StdAt(Now)) : w.TargetStdM;
            // A kit goes only to somebody whom the own camera has shown. It looks ahead, so a boat that lies along the bank comes up once more with its bow at them.
            bool BowOn(Vec3? place)
            {
                runUp = !Rolls && faced < 2 && place is { } s ? RunUp(s, aim) : null;
                if (runUp is null) return false;
                (stand, spot) = (place, null);
                faced++;
                Enter("Back", "LookForPerson");
                return true;
            }
            void Hand()
            {
                if (seen) { Enter("Handing", "HandOver"); still = Now; }
                else if (!BowOn(stand)) Enter("Looking", "LookForPerson");
            }
            // Somebody who drifts is only there where somebody sees them now. The word of the station says along which line to look.
            bool sees = person is not null && Now - person.AtS < 15, drifts = w.Call is { } said && WayOf(said).Length >= 2 || !Rolls && sees && person!.Moves && person.SpeedMps >= DriftMeeting.FastMps;
            if (drifts && state is "Approach" or "Handing" && !sees) { _orders.Clear(); passed.Clear(); Enter("Along", "LookForPerson"); }
            // Who goes by with the river is met on the way. Everybody else has to be in front of the own camera first, whoever told where they are.
            bool passing = drifts && person is { Moves: true } && person.SpeedMps >= DriftMeeting.FastMps;
            void Meet() { if (passing || seen) { Enter("Handing", "HandOver"); still = Now; } else Hand(); }
            bool NoWay(Vec3 to)
            {
                // The river gauge or a word from others may just have changed the map. One new look at it, then it is certain.
                if (Now - _stuckOutAt < 2) return Fail("NO_WAY");
                if (double.IsNaN(lost)) { lost = Now; _entry = null; return false; }
                if (Now - lost < 6) return false;
                Note($"no way from ({p.X:F0},{p.Y:F0}) to ({to.X:F0},{to.Y:F0}): {(Ways().Free(to.X, to.Y) ? "cut off" : "the place itself is closed")}, water {_riseM:F2} m up");
                return Fail("NO_WAY");
            }
            switch (state)
            {
                case "Along":
                    if (sees) { Enter("Approach", "Approach"); return false; }
                    if (!began) since = Now; // The way there is no part of the search.
                    if (Now - since > 700) return Fail("NOT_FOUND");
                    var open = WayOf(w.Call!).Where(q => !passed.Exists(o => Flat(o.P - q) < 7)).ToArray();
                    if (open.Length == 0)
                    {
                        // The whole line, and nobody there. Something that drifts can have passed behind the camera, so it is looked at once more.
                        if (++rounds >= 3) return Fail("NOT_FOUND");
                        passed.Clear();
                        return false;
                    }
                    var nearest = open.MinBy(q => Flat(q - p));
                    if (Ways().NearestFree(nearest.X, nearest.Y, 30) is not { } next || To(next.X, next.Y).Seconds(p.X, p.Y) is null) { passed.Add((nearest, Now)); return false; }
                    if (Travel("Along", new(next.X, next.Y, 0), 8, began ? 1.6 : null) != Going.OnTheWay) { passed.Add((nearest, Now)); began = true; }
                    return false;
                case "Going":
                    if (spotted && Flat(aim - p) < 45) { Enter("Approach", "Approach"); return false; }
                    // The line of the river can be reached somewhere else than just where they are thought to be now.
                    if (drifts && !sees) { w.AtPlaceS ??= Now; passed.Clear(); Enter("Along", "LookForPerson"); return false; }
                    var (share, first) = Entry(aim, std);
                    if (first is not { } entry) { Note($"no place to begin at near ({aim.X:F0},{aim.Y:F0}) ±{std:F1} m"); return Fail("NO_WAY"); }
                    switch (Travel("Way", entry, Math.Max(4, Math.Min(12, std * 0.5)), !Rolls && !drifts && Flat(entry - p) < SlowBeforeBankM ? BankMps : null))
                    {
                        case Going.NoWay: return NoWay(entry);
                        case Going.OnTheWay: lost = double.NaN; break;
                        case Going.There: w.AtPlaceS = Now; if (drifts) { passed.Clear(); Enter("Along", "LookForPerson"); } else Enter("Looking", "LookForPerson"); break;
                    }
                    return false;
                case "Looking":
                    if (seen && (relooks == 0 || BerthBeside(aim) is not null)) { Enter("Approach", "Approach"); return false; }
                    w.Absence ??= new(aim, std * 1.15, 110);
                    if (w.Absence.LogRatio(std) <= -Answer) return Fail("NOBODY_THERE", "nothing");
                    // A slow boat lies with its bow in the current, and then its camera looks along the bank. Near a place that is well known it turns to it soon, not at the very end.
                    if (!Rolls && !drifts && faced == 0 && std < 6 && Now - since > 20 && Flat(aim - p) < LookedAtM && BowOn(BerthBeside(aim))) return false;
                    // Before it gives up it comes up to the place itself with its bow at it.
                    if (Now - since > 420 || spots > 40) return !BowOn(BerthBeside(aim)) && Fail("NOT_FOUND");
                    if (spot is not { } look)
                    {
                        // The next place to look from: as near to the likeliest unseen spot as the vehicle can get.
                        if (w.Absence.NextSpot(std, 8) is not { } unseen) return !BowOn(BerthBeside(aim)) && Fail("NOT_FOUND");
                        spots++;
                        if (NearestStop(unseen.X, unseen.Y, 24) is not { } near || To(near.X, near.Y).Seconds(p.X, p.Y) is null) { w.Absence.Give(unseen, 8); return false; }
                        (spot, still) = (new(near.X, near.Y, 0), double.NaN);
                        return false;
                    }
                    bool softly = !Rolls && Flat(look - p) < 9;
                    var went = double.IsNaN(still) ? Travel(softly ? "SearchSlow" : "Search", look, 3, Rolls ? 1.2 : softly ? 0.6 : 1.3) : Going.There;
                    if (went == Going.NoWay) { w.Absence.Give(look, 8); spot = null; }
                    if (went == Going.There)
                    {
                        if (double.IsNaN(still)) still = Now;
                        if (Now - still > 2.5) { w.Absence.Give(look, 5); spot = null; } // What cannot be seen from here will not be seen from here later either.
                    }
                    return false;
                case "Back" or "Face":
                    if (seen) { Enter("Approach", "Approach"); return false; }
                    bool facing = state == "Face";
                    // It comes up to the bank with the bow at it. The last meters are as slow as in the approach itself; at 0.7 m/s the guard saw the bank too late to keep off it.
                    bool closeIn = facing && Flat(stand!.Value - p) < 9;
                    switch (Travel(closeIn ? "LookAshoreSlow" : facing ? "LookAshore" : "RunUp", facing ? stand!.Value : runUp!.Value, facing ? 1 : 4, closeIn ? 0.35 : facing ? 0.7 : 1.3))
                    {
                        case Going.NoWay: Enter("Looking", "LookForPerson"); break;
                        case Going.There: if (facing) Enter("Looking", "LookForPerson"); else Enter("Face", "LookForPerson"); break;
                        default: if (Now - since > 120) Enter("Looking", "LookForPerson"); break;
                    }
                    return false;
                case "Approach":
                    if (person is null) { Enter("Looking", "LookForPerson"); return false; }
                    double far = Flat(aim - p);
                    if (far > 70 && !drifts) { Enter("Going", "Way"); return false; }
                    // On wheels it can stop at once. A boat that is still moving would drift on toward the bank.
                    if (Rolls && seen && far <= HandOverM && far >= Math.Min(3, _ability.RadiusM + 1)) { Hand(); return false; }
                    if (Now - since > 300) return Fail("TIMEOUT_Approach");
                    if (drifts && person.Moves && person.SpeedMps >= DriftMeeting.FastMps && !Rolls)
                    {
                        var drift = new Vec3(person.East, person.North, 0);
                        double away = ahead is { } a ? DriftMeeting.Passes(aim, drift, a) : double.PositiveInfinity;
                        if (away > HandOverM - 1 || away < _ability.RadiusM + 1.5)
                        {
                            var here = To(p.X, p.Y);
                            ahead = DriftMeeting.Place(aim, drift, (x, y) => Ways().Free(x, y) ? here.Seconds(x, y) * _ability.CruiseMps / 1.5 : null, _ability.RadiusM + 2.5, HandOverM + 0.5);
                        }
                        if (ahead is { } wait)
                        {
                            stand = wait;
                            var on = Travel("Await", wait, 2, 1.5);
                            if (on == Going.There) { Enter("Handing", "HandOver"); still = Now; }
                            if (on != Going.NoWay) return false;
                            ahead = null;
                        }
                    }
                    // Below a steep bank the only water that is deep enough can lie at the very end of the reach.
                    if ((Beside(aim, tries) ?? BerthBeside(aim)) is not { } beside)
                    {
                        Note($"no place beside ({aim.X:F0},{aim.Y:F0})");
                        // The first look from far away can be some meters wrong, and then the place is on land. Another look comes before the answer that there is none.
                        if (++relooks > 2) return Fail("NO_WAY");
                        Enter("Looking", "LookForPerson");
                        return false;
                    }
                    stand = beside;
                    if (drifts && far <= HandOverM - 0.5) { Meet(); return false; }
                    // Near enough and nearly at rest: there is no reason to go still closer to the bank.
                    if (!Rolls && !drifts && far <= Math.Max(HandOverM - 1.5, Flat(aim - beside) + 0.3) && Flat(_body.Velocity) < 0.5) { stand = p with { Z = 0 }; Hand(); return false; }
                    // Within reach, and the sounders say that the bank comes up: it stops here. Going on ends with the guard that takes it away from them again.
                    if (!Rolls && !drifts && far <= FarthestHandOverM && Flat(_body.Velocity) < 0.8 && _under.Count > 0 && _under.Values.Min(k => k.UnderM + 1.5 * Math.Min(0, k.Mps)) < BankNearM) { stand = p with { Z = 0 }; Hand(); return false; }
                    // Before a bank a boat does not brake at the last moment: the last meters are slow all the way.
                    bool creeps = !Rolls && !drifts && Flat(beside - p) < 10;
                    // Where the current sets toward them it does not stop within the last meters at that speed, and the guard takes it away from there. So it comes in slower still.
                    double set = creeps ? Math.Max(0, ((aim.X - p.X) * _flow.X + (aim.Y - p.Y) * _flow.Y) / Math.Max(1, far)) : 0;
                    bool gently = creeps && Flat(beside - p) < 5 && (set > 0.1 || Flat(_flow) > 0.25);
                    switch (Travel(gently ? "CreepGently" : creeps ? "Creep" : "Approach", beside, gently ? 1 : 1.5, Rolls ? 1.2 : gently ? 0.25 : creeps ? 0.5 : drifts ? 1.5 : 1.0))
                    {
                        case Going.NoWay: return NoWay(beside);
                        case Going.OnTheWay: lost = double.NaN; break;
                        // It is near enough here. Holding the place that it had in mind would take it on toward the bank.
                        case Going.There: if (!Rolls && !drifts && far <= FarthestHandOverM) stand = p with { Z = 0 }; Meet(); break;
                    }
                    return false;
                default: // Handing
                    // In slow water both drift alike, and a boat that held its place would lose somebody who drifts. In fast water it lies ahead of them and lets them pass.
                    // Not where the water would carry it onto something that lies still: whoever clings to a wreck is beside that wreck.
                    if (drifts && ahead is null) { if (CarriedOnto(25)) Stay("HandOver"); else _body.Clear(); }
                    else if (!Rolls && stand is { } place && Flat(place - p) < 15) { if (_body.LegName != "FleetHandOver" || !_body.HasLeg) _body.Hold("FleetHandOver", place); }
                    else Stay("HandOver");
                    if (seen) _orders.Add("supply:" + w.Id); else _orders.Remove("supply:" + w.Id);
                    if (_kits < kits)
                    {
                        _orders.Clear();
                        if (person is not null) Tell(person, NearCamera, 0.5, true);
                        EndWork("Completed", "HANDED_OVER", new() { ["verdict"] = "served", ["x"] = N(aim.X, "0.0"), ["y"] = N(aim.Y, "0.0"), ["std"] = N(std, "0.0"), ["kitsLeft"] = _kits.ToString(CultureInfo.InvariantCulture) });
                        return true;
                    }
                    if (ahead is { } waits && person is not null)
                    {
                        // They come toward it, or they are still beside it.
                        bool coming = (aim.X - waits.X) * person.East + (aim.Y - waits.Y) * person.North < 0;
                        if (Now - still < 150 && (coming ? DriftMeeting.Passes(aim, new(person.East, person.North, 0), waits) < HandOverM + 1 : Flat(aim - p) < HandOverM + 1.5)) return false;
                        ahead = null;
                        still = double.NegativeInfinity;
                    }
                    // The way ends in the middle of a cell of the map, and that can be a few meters from the berth. Holding the berth closes them; only who comes no nearer has to begin again.
                    bool closes = !Rolls && !drifts && stand is { } berth && Flat(berth - p) < 7 && Flat(berth - aim) <= FarthestHandOverM + 0.1;
                    if (Flat(aim - p) > HandOverM + (Rolls ? 2 : 1) && !closes || Now - still > (closes ? 60 : 40))
                    {
                        _orders.Clear();
                        // Beside somebody who drifts a try can be over in a moment. That is no reason to leave them to the river.
                        if (++tries > (drifts ? 12 : 4)) return Fail("HAND_OVER_FAILED");
                        Enter("Approach", "Approach");
                    }
                    return false;
            }
        }
        _steps.Add(new("Deliver", () => { }, Tick, 2400, false));
    }

    private (double Share, Vec3? At) Entry(Vec3 at, double std)
    {
        var map = Ways();
        if (_entry is { } e && ReferenceEquals(e.Map, map) && Flat(e.For - at) < 2 && e.At is not null) return (1, e.At);
        var here = To(_body.Position.X, _body.Position.Y);
        Vec3? best = null;
        double least = double.PositiveInfinity, within = Math.Max(Rolls ? HandOverM : HandOverM + 0.5, 2 * std);
        // The nearest place that the vehicle can get to. A place that is a little farther but on this side of the water is better than one beyond it.
        int rings = (int)Math.Ceiling(within / (within < 24 ? 1.5 : 4));
        for (int ring = 0; ring <= rings; ring++)
            for (int k = 0; k < 24; k++)
            {
                double r = within * ring / rings;
                // Where somebody stands, nobody else can stand: the planner would refuse that place at the very end of the way.
                if (std < 8 && r < _ability.RadiusM + 3.5) continue;
                double x = at.X + r * Math.Cos(k * Math.PI / 12), y = at.Y + r * Math.Sin(k * Math.PI / 12);
                // Beside a steep bank the only place with enough water can lie between the cells of the map. The way leads to the cell next to it.
                (double X, double Y)? by = map.Free(x, y) ? (x, y) : std < 14 && !Rolls && !_ability.ControlsHeight && Floats(x, y) ? map.NearestFree(x, y, 6) : null;
                if (by is not { } to || here.Seconds(to.X, to.Y) is not { } s) continue;
                double cost = r * 3 + s * 0.2;
                if (cost < least) (least, best) = (cost, new(to.X, to.Y, 0));
            }
        _entry = (map, at, best);
        return (1, best);
    }

    private (WayMap Map, Vec3 For, Vec3? At)? _entry;

    /// <summary>
    /// Whether the hull floats at this very place with the usual water below it, whichever way it points. The map asks for the middles of its cells only, and beside a
    /// steep bank that is too coarse: the one place from which somebody can be reached lies between two of them.
    /// </summary>
    private bool Floats(double x, double y)
    {
        double deep = -(_ability.HalfHeightM + ReliefKeelM), around = _ability.RadiusM + 1;
        bool Off(double px, double py, double r) => Math.Pow(px - x, 2) + Math.Pow(py - y, 2) > r * r;
        return ChartZ(x, y) < deep && Rim.All(q => ChartZ(x + around * q.X, y + around * q.Y) < deep)
            && _shut.All(s => Off(s.X, s.Y, s.R)) && _ways.Values.All(w => w.Kind != "blocked" || w.For != "surface" || Off(w.X, w.Y, w.RadiusM + _ability.RadiusM + 0.8))
            && _config.Chart.All(c => c.TopZ - _riseM <= -_ability.HalfHeightM - 0.8 || Off(c.X, c.Y, c.RadiusM + _ability.RadiusM + 1.5));
    }

    /// <summary>The usual place beside somebody, or else the one at the very end of the reach. Who offers the work asks the same question as who does it.</summary>
    private Vec3? BerthBeside(Vec3 person) => Beside(person, 0) ?? (Rolls ? null : Beside(person, -1));

    /// <summary>A place to stand at beside somebody: near enough to hand over, and not so near that it becomes a danger.</summary>
    private Vec3? Beside(Vec3 person, int tries)
    {
        var map = Ways();
        var here = To(_body.Position.X, _body.Position.Y);
        double clear = Math.Max(HandOverNearM, _ability.RadiusM + 2) , least = double.PositiveInfinity, far = tries < 0 ? FarthestHandOverM : Math.Max(clear + 0.5, HandOverM - (Rolls ? 1.5 : 1) - 0.5 * tries);
        Vec3? best = null;
        bool ashore = !Rolls && !_ability.ControlsHeight && (_work?.Call is not { } call || WayOf(call).Length < 2); // Who drifts is set along just as the boat is.
        // The end of the reach is looked at too: below a steep bank half a meter more is the difference between water and ground.
        for (double r = clear; r <= far + 1e-6; r = r < far - 1e-6 ? Math.Min(r + (r >= HandOverM - 1 ? 0.4 : 1), far) : far + 1)
            for (int k = 0; k < 24; k++)
            {
                double x = person.X + r * Math.Cos(k * Math.PI / 12), y = person.Y + r * Math.Sin(k * Math.PI / 12);
                double? way = null;
                if (map.Free(x, y)) way = here.Seconds(x, y);
                else if (!Rolls && !_ability.ControlsHeight && Floats(x, y) && map.NearestFree(x, y, 6) is { } by) way = here.Seconds(by.X, by.Y) + 5;
                if (way is not { } s) continue;
                // On the water it has to stay there against the current, so it wants room around it.
                // A current that sets toward the bank carries it up there in the seconds of the hand-over. Another side of the same place is worth a way round.
                if (ashore) s += SetAshoreS * Math.Max(0, (_flow.X * (person.X - x) + _flow.Y * (person.Y - y)) / r);
                if (!Rolls) { s += tries < 0 ? 6 * (r - clear) : 6 * (far - r); for (int q = 0; q < 8; q++) if (!map.Free(x + 7 * Math.Cos(q * Math.PI / 4), y + 7 * Math.Sin(q * Math.PI / 4))) s += 15; else if (ChartZ(x + 4 * Math.Cos(q * Math.PI / 4), y + 4 * Math.Sin(q * Math.PI / 4)) > -(_ability.HalfHeightM + ReliefKeelM + 0.6)) s += 8; }
                if (s < least) (least, best) = (s, new(x, y, 0));
            }
        return best;
    }

    // ---- To look from above ----

    private double SurveyHeight() => _visibilityM is { } far ? Math.Clamp(far / SightRanges, 22, SurveyUpM) : SurveyUpM;

    private void Climb(Vec3 to, double up)
    {
        double z = RidgeZ(_body.Position, to) + up;
        if (Up < 2) { _steps.Add(PadClear("TakeoffClear")); _steps.Add(Height("Takeoff", () => Math.Max(Floor + 18, Math.Min(z, ChartZ(_body.Position.X, _body.Position.Y) + up)))); }
        if (Flat(to - _body.Position) > 25) _steps.Add(Leg("Transit", () => [new(to.X, to.Y, RidgeZ(_body.Position, to) + up)], 10));
    }

    private readonly Dictionary<string, (double AtS, Vec3[] Route)> _unfinished = new(StringComparer.Ordinal);

    /// <summary>What is left of an area that this vehicle has searched in part. Somebody who drifts is not where the rest is, so for them it begins anew.</summary>
    private Vec3[]? RestOf(SupportCall c) => c.Kind is "sweep" or "search" && WayOf(c).Length < 2 && _unfinished.TryGetValue(c.CallId, out var u) && Now - u.AtS < 1500 ? u.Route : null;

    private void KeepRest(Work w)
    {
        if (w.Call is not { Kind: "sweep" or "search" } c) return;
        if (_body.LegName == "FleetSearch" && _body.HasLeg && _body.RemainingRoute is { Count: > 0 } left) _unfinished[c.CallId] = (Now, [_body.Position, .. left]);
        else if (Activity != "Transit" && Activity != "Takeoff" && Activity != "TakeoffClear") _unfinished.Remove(c.CallId);
    }

    // ---- To look along the ways ----

    private const double PatrolLaneM = 34, PatrolMps = 1.4, MostPatrolS = 700, AshoreM = 34, RunUpM = 14, TurnToShoreS = 25;
    private bool Patrols => _ability.Capabilities.Contains("surface-verification") || _ability.Capabilities.Contains("ground-verification");
    private readonly Dictionary<string, PatrolCover> _covers = new(StringComparer.Ordinal);

    private PatrolCover CoverOf(SupportCall c)
    {
        double width = Math.Clamp(Number(c.With ?? [], "width", 4 * c.StdM), 40, 600), height = Math.Clamp(Number(c.With ?? [], "height", 4 * c.StdM), 40, 600);
        return _covers.TryGetValue(c.CallId, out var known) && (known.Covers(c.X, c.Y, width, height) || known.Holds(c.X, c.Y, width, height)) ? known : _covers[c.CallId] = new(c.X, c.Y, width, height);
    }

    /// <summary>How many of the places of an area that fit were seen on patrol.</summary>
    public (int Seen, int All) SeenOf(string call, Func<double, double, bool> of) =>
        _covers.TryGetValue(call, out var c) && Enumerable.Range(0, c.Count).Where(i => c.Middle(i) is var m && of(m.X, m.Y)).ToArray() is var cells ? (cells.Count(c.Seen), cells.Length) : (0, 0);

    /// <summary>Where to begin, and which share of what is still open lies beside a way of this vehicle.</summary>
    private (Vec3? Near, double Share, int Open) Patrol(PatrolCover cover, Vec3 from)
    {
        var here = To(from.X, from.Y);
        var (best, near, reached, open) = (double.PositiveInfinity, (Vec3?)null, 0, 0);
        for (int i = 0; i < cover.Count; i++)
        {
            if (!cover.Open(i)) continue;
            open++;
            var (x, y) = cover.Middle(i);
            if (NearestStop(x, y, PatrolLaneM / 2) is not { } stop || here.Seconds(stop.X, stop.Y) is not { } s) continue;
            reached++;
            if (s < best) (best, near) = (s, new(stop.X, stop.Y, 0));
        }
        return (near, open == 0 ? 0 : (double)reached / open, open);
    }

    /// <summary>Whether the ground lets the camera see somebody who stands there, by the chart.</summary>
    private bool InSight(Vec3 from, double x, double y)
    {
        double d = Math.Sqrt(Math.Pow(x - from.X, 2) + Math.Pow(y - from.Y, 2)), a = Math.Max(0, ChartZ(from.X, from.Y)) + 0.8, b = Math.Max(0, ChartZ(x, y)) + 0.9;
        for (double s = 4; s < d - 2; s += 4) if (ChartZ(from.X + (x - from.X) * s / d, from.Y + (y - from.Y) * s / d) > a + (b - a) * s / d) return false;
        return true;
    }

    /// <summary>
    /// Places from which the vehicle can point its camera at what lies too far beside its ways to come into the picture in passing: it begins a little way off and goes
    /// slowly up to the edge, so that the bow points at the place.
    /// </summary>
    private List<(int Cell, Vec3 Begin, Vec3 Stop)> Ashore(PatrolCover cover)
    {
        var looks = new List<(int, Vec3, Vec3)>();
        for (int i = 0; i < cover.Count; i++)
        {
            if (cover.Seen(i)) continue;
            var (x, y) = cover.Middle(i);
            if (NearestStop(x, y, PatrolLaneM / 2) is not null || NearestStop(x, y, AshoreM) is not { } stop || !InSight(new(stop.X, stop.Y, 0), x, y)) continue;
            if (RunUp(new(stop.X, stop.Y, 0), new(x, y, 0)) is { } begin) looks.Add((i, begin, new(stop.X, stop.Y, 0)));
        }
        return looks;
    }

    /// <summary>
    /// A boat or a vehicle on wheels looks at an area from its own ways: always to the nearest place that nobody has seen yet. What lies behind a hill stays open and
    /// is said so, for whoever can look from above.
    /// </summary>
    private void PlanPatrol(SupportCall c)
    {
        var w = _work!;
        var cover = w.Cover = CoverOf(c);
        int goal = -1;
        double still = double.NaN;
        var stop = Vec3.Zero;
        // What may be somebody gets a second look from near by before the way goes on.
        var looked = new HashSet<string>(StringComparer.Ordinal);
        (string Id, double Since, Vec3 Stop, bool There)? closer = null;
        List<(int Cell, Vec3 Begin, Vec3 Stop)>? ashore = null;
        (int Cell, Vec3 Begin, Vec3 Stop, bool Faces)? look = null;
        bool all = false;
        bool LooksCloser(Vec3 p)
        {
            if (closer is { } c1)
            {
                if (Now - c1.Since < 75 && _persons.People.FirstOrDefault(o => o.Id == c1.Id) is { LogOdds: > -1.5 and < PersonTracker.Likely })
                {
                    if (!c1.There && Travel("LookCloser", c1.Stop, 2.5, Rolls ? 1.2 : 0.7) != Going.OnTheWay) closer = c1 with { There = true, Since = Now - 60 };
                    if (closer.Value.There) Stay("LookCloser");
                    return true;
                }
                closer = null;
                goal = -1;
            }
            if (looked.Count >= 6 || _persons.People.Where(o => !looked.Contains(o.Id) && o.LogOdds is > -1 and < PersonTracker.Likely && Now - o.AtS < 60).Select(o => (o.Id, o.X, o.Y, D: Flat(new Vec3(o.X, o.Y, 0) - p)))
                .Where(o => o.D < 60).OrderBy(o => o.D).ThenBy(o => o.Id, StringComparer.Ordinal).FirstOrDefault() is not { Id: not null } d) return false;
            looked.Add(d.Id);
            if (NearestStop(d.X, d.Y, 24) is not { } near || To(near.X, near.Y).Seconds(p.X, p.Y) is null) return false;
            closer = (d.Id, Now, new(near.X, near.Y, 0), false);
            return true;
        }
        bool Tick()
        {
            if (!_body.KnowsPlace) return false;
            var p = _body.Position;
            if (LooksCloser(p)) return false;
            if (look is { } l)
            {
                var going = cover.Seen(l.Cell) ? Going.NoWay : l.Faces ? Travel("LookAshore", l.Stop, 3, 0.7) : Travel("Patrol", l.Begin, 5, PatrolMps);
                if (going == Going.There && !l.Faces) look = l with { Faces = true };
                else if (going == Going.NoWay || going == Going.There && !double.IsNaN(still) && Now - still > 2.5) { ashore!.RemoveAll(a => a.Cell == l.Cell); (look, goal) = (null, -1); }
                else if (going == Going.There && double.IsNaN(still)) still = Now;
                if (look is not null) return false;
            }
            if (goal >= 0 && !cover.Open(goal)) goal = -1;
            if (goal < 0)
            {
                if (Now - _stepStart > MostPatrolS) return true;
                var here = To(p.X, p.Y);
                double best = double.PositiveInfinity;
                for (int i = 0; i < cover.Count; i++)
                {
                    if (!cover.Open(i)) continue;
                    var (x, y) = cover.Middle(i);
                    if (NearestStop(x, y, PatrolLaneM / 2) is not { } q || here.Seconds(q.X, q.Y) is not { } s) { cover.Give(i); continue; }
                    // What lies ahead is seen on the way; for what lies behind it has to turn.
                    if (Math.Abs(Norm(Math.Atan2(y - p.Y, x - p.X) * 180 / Math.PI - _body.YawDeg)) > 90) s += 12;
                    if (s < best) (best, goal, stop) = (s, i, new(q.X, q.Y, 0));
                }
                still = double.NaN;
                ashore ??= Ashore(cover);
                ashore.RemoveAll(a => cover.Seen(a.Cell));
                foreach (var a in ashore)
                    if (here.Seconds(a.Begin.X, a.Begin.Y) is { } s && s + TurnToShoreS < best) (best, look) = (s + TurnToShoreS, (a.Cell, a.Begin, a.Stop, false));
                if (look is not null) return false;
                if (goal < 0) return all = true;
            }
            bool softly = !Rolls && Flat(stop - p) < 9;
            var went = double.IsNaN(still) ? Travel(softly ? "PatrolSlow" : "Patrol", stop, 4, softly ? 0.7 : PatrolMps) : Going.There;
            if (went == Going.NoWay) { cover.Give(goal); goal = -1; }
            else if (went == Going.There)
            {
                if (double.IsNaN(still)) still = Now;
                else if (Now - still > 2.5) { cover.Give(goal); goal = -1; }
            }
            return false;
        }
        _steps.Add(new("Patrol", () => { }, Tick, MostPatrolS + 200, false));
        _steps.Add(new("Judge", () =>
        {
            // Only whoever has been everywhere has seen what it can. With the time over, the rest is there for the next time.
            cover.Finished = all;
            var r = cover.Result();
            r["verdict"] = cover.Coverage >= 0.85 ? "swept" : "partly";
            if (r["verdict"] == "swept") EndWork("Completed", "SWEPT", r); else EndWork("Failed", all ? "SEEN_WHAT_IT_CAN" : "TIME_FOR_ONE_LOOK_OVER", r);
        }, () => true));
    }

    private void PlanSearch(SupportCall c)
    {
        double width = Math.Clamp(c.With is { } a ? Number(a, "width", 4 * c.StdM) : 4 * c.StdM, 40, 600), height = Math.Clamp(c.With is { } b ? Number(b, "height", 4 * c.StdM) : 4 * c.StdM, 40, 600);
        double up = SurveyHeight(), swath = 2 * up * Math.Tan(33 * Math.PI / 180) * 0.9;
        bool alongX = width >= height;
        double length = alongX ? width : height, across = alongX ? height : width;
        int passes = Math.Max(1, (int)Math.Ceiling((across - swath * 0.3) / swath));
        double side = Math.Sign(alongX ? _body.Position.Y - c.Y : _body.Position.X - c.X), along = Math.Sign(alongX ? _body.Position.X - c.X : _body.Position.Y - c.Y);
        (side, along) = (side == 0 ? 1 : side, along == 0 ? 1 : along);
        var route = new List<Vec3>();
        for (int i = 0; i < passes; i++, along = -along)
        {
            double off = side * across * (0.5 - (i + 0.5) / passes);
            Vec3 P(double q) => alongX ? new(c.X + q, c.Y + off, 0) : new(c.X + off, c.Y + q, 0);
            var (head, tail) = (P(along * length / 2), P(-along * length / 2));
            double z = RidgeZ(head, tail) + up;
            route.Add(head with { Z = z });
            route.Add(tail with { Z = z });
        }
        var w = _work!;
        w.Area = new(new(c.X, c.Y, 0), width, height);
        // Down one side of the river and back on the other, when it is somebody who drifts.
        var stream = c.Kind == "search" ? WayOf(c) : [];
        if (stream.Length >= 2)
        {
            var out1 = new List<Vec3>();
            var back1 = new List<Vec3>();
            double lane = Math.Min(20, 0.35 * swath);
            for (int i = 0; i < stream.Length; i++)
            {
                var d = stream[Math.Min(stream.Length - 1, i + 1)] - stream[Math.Max(0, i - 1)];
                double l = Math.Max(1, Flat(d)), z = RidgeZ(stream[Math.Max(0, i - 1)], stream[Math.Min(stream.Length - 1, i + 1)]) + up;
                out1.Add(new(stream[i].X - d.Y / l * lane, stream[i].Y + d.X / l * lane, z));
                back1.Add(new(stream[i].X + d.Y / l * lane, stream[i].Y - d.X / l * lane, z));
            }
            back1.Reverse();
            route = [.. out1, .. back1];
            if (Flat(route[^1] - _body.Position) < Flat(route[0] - _body.Position)) route.Reverse();
            (width, height) = (stream.Max(p => p.X) - stream.Min(p => p.X) + 40, stream.Max(p => p.Y) - stream.Min(p => p.Y) + 40);
        }
        // What was seen before stays seen: a search that this vehicle had to leave goes on where it stopped.
        if (RestOf(c) is { } open) route = [.. open];
        var others = NotTaken(c);
        PersonTracker.Person? Found()
        {
            if (c.Kind != "search") return null;
            if (stream.Length < 2) return _persons.Near(c.X, c.Y, 2.5 * c.StdM + 15, Now, PersonTracker.Likely, others);
            return _persons.People.FirstOrDefault(p => p.LogOdds >= PersonTracker.Likely && others(p) && p.At(Now) is var a && stream.Any(q => Math.Pow(a.X - q.X, 2) + Math.Pow(a.Y - q.Y, 2) < 70 * 70));
        }
        Climb(route[0], up);
        _steps.Add(new("Search", () => { _legSpeed = Math.Min(0.85 * _ability.CruiseMps, 0.13 * swath); _body.Go("FleetSearch", route, 9, _legSpeed, false); }, () => Found() is not null || _body.CompletedLegs > _legsBefore, 1200));
        // What may be somebody gets a second look from lower down.
        var looked = new HashSet<string>(StringComparer.Ordinal);
        int legs = -1;
        PersonTracker.Person? Doubt() => _persons.People.Where(p => !looked.Contains(p.Id) && p.LogOdds is > -1 and < PersonTracker.Likely && Now - p.AtS < 400 && Math.Abs(p.X - c.X) < width / 2 + 25 && Math.Abs(p.Y - c.Y) < height / 2 + 25)
            .OrderByDescending(p => p.LogOdds).ThenBy(p => p.Id, StringComparer.Ordinal).FirstOrDefault();
        _steps.Add(new("LookCloser", () => legs = -1, () =>
        {
            if (legs >= 0 && _body.CompletedLegs <= legs && _body.HasLeg && Now - _stepStart < 260) return false;
            if (Found() is not null || looked.Count >= 4 || Now - _stepStart > 200 || Doubt() is not { } p) return true;
            looked.Add(p.Id);
            legs = _body.CompletedLegs;
            _legSpeed = 3;
            // Who drifts is not where the picture was taken, and goes on while the aircraft comes back. The chart knows the mean current, and in the middle of a river that rises it is
            // faster by half and more. So the look begins where the mean has them and goes on down to where the fastest water would.
            double pace = stream.Length >= 2 && c.With is { } said ? Math.Clamp(Number(said, "mps", 0), 0, 3) : 0;
            Vec3 Later(double s) => StreamLine.Carry(stream, new(p.X, p.Y, 0), pace * (Now - p.AtS + s));
            var there = Later(Flat(Later(0) - _body.Position) / 3);
            double soon = Now - p.AtS + Flat(there - _body.Position) / 3 + 30;
            double z = ChartZ(there.X, there.Y) + Math.Max(20, up * 0.55);
            _body.Go("FleetLookCloser", [.. Ring(there with { Z = z }, 9, 4, 45), .. pace > 0 ? ((double[])[1.0, 1.4, 1.8]).Select(f => StreamLine.Carry(stream, new(p.X, p.Y, 0), f * pace * soon) with { Z = z }) : [there with { Z = z }]], 4, 3, false);
            return false;
        }, 300, false));
        _steps.Add(new("Judge", () =>
        {
            var r = w.Area!.Result(_knowledge, _visibilityM);
            r.Remove("marks");
            r.Remove("hits");
            var found = Found();
            r["verdict"] = c.Kind == "sweep" ? "swept" : found is not null ? "found" : "nothing";
            if (found is not null) (r["x"], r["y"], r["std"]) = (N(found.X, "0.0"), N(found.Y, "0.0"), N(found.StdM, "0.0"));
            EndWork("Completed", r["verdict"].ToUpperInvariant(), r);
        }, () => true));
    }

    private void PlanScout(SupportCall c)
    {
        var way = WayOf(c);
        if (way.Length < 2) { EndWork("Failed", "NO_WAY_GIVEN"); return; }
        double up = Math.Min(40, SurveyHeight());
        int before = _ways.Count;
        Climb(way[0], up);
        _steps.Add(Leg("Scout", () => [.. way.Select((p, i) => p with { Z = RidgeZ(way[Math.Max(0, i - 1)], p) + up })], 8, 0.9 * _ability.CruiseMps, 600));
        _steps.Add(new("Scouted", () => EndWork("Completed", "WAY_SEEN", new() { ["verdict"] = _ways.Count > before ? "blocked" : "clear", ["found"] = (_ways.Count - before).ToString(CultureInfo.InvariantCulture) }), () => true));
    }

    /// <summary>Stays over somebody who moves and tells everybody where.</summary>
    private void PlanTrack()
    {
        var w = _work!;
        double told = double.NegativeInfinity;
        Climb(w.Target, 35);
        _steps.Add(new("Track", () => told = double.NegativeInfinity, () =>
        {
            var p = Sought(w);
            if (p is { Supplied: true } || Now - _stepStart > 420) { EndWork("Completed", p is null ? "LOST_FROM_SIGHT" : "TRACKED"); return true; }
            if (p is not null) { var (x, y) = p.At(Now); w.Target = new(x, y, 0); }
            if (Now - told > 9 || !_body.HasLeg)
            {
                told = Now;
                double z = ChartZ(w.Target.X, w.Target.Y) is var g && g > 0 ? g + 35 : 35;
                double a = Math.Atan2(_body.Position.Y - w.Target.Y, _body.Position.X - w.Target.X) * 180 / Math.PI;
                _legSpeed = 3;
                _body.Go("FleetTrack", Ring(w.Target with { Z = z }, 14, 6, a + 60), 5, 3, true);
            }
            return false;
        }, 460, false));
    }

    /// <summary>Hangs high between the station and somebody whom the station does not hear.</summary>
    /// <summary>
    /// Where the aircraft hears both, by the chart: with free sight to the vehicle and to the station, and with the longer of the two ways as short as it gets.
    /// </summary>
    private Vec3 RelayPost(Vec3 vehicle)
    {
        var station = new Vec3(_config.Home.X, _config.Home.Y, Math.Max(0, ChartZ(_config.Home.X, _config.Home.Y)) + 3);
        vehicle = vehicle with { Z = Math.Max(0, ChartZ(vehicle.X, vehicle.Y)) + 1 };
        double Hidden(Vec3 a, Vec3 b)
        {
            double length = Flat(b - a), worst = 0;
            for (double d = 12; d < length - 6; d += 12) { var p = a + (b - a) * (d / length); worst = Math.Max(worst, ChartZ(p.X, p.Y) + 4 - p.Z); }
            return worst;
        }
        var (best, post) = (double.PositiveInfinity, vehicle);
        foreach (double up in (double[])[70, 95])
            for (double share = 0; share <= 0.75; share += 0.125)
            {
                var p = vehicle + (station - vehicle) * share;
                p = p with { Z = Math.Max(0, ChartZ(p.X, p.Y)) + up };
                double cost = Math.Max((p - vehicle).Length, (p - station).Length) + up + 60 * (Hidden(p, vehicle) + Hidden(p, station));
                if (cost < best) (best, post) = (cost, p);
            }
        return post;
    }

    /// <summary>
    /// The aircraft goes where it hears both and passes on what each of them says. It goes along when the vehicle does, and it is free again as soon as the two hear
    /// each other without it.
    /// </summary>
    private void PlanRelay()
    {
        var w = _work!;
        string id = w.Call?.With?.GetValueOrDefault("vehicle") ?? "";
        (VehicleTrack Track, double HeardS)? Other() => _peers.TryGetValue(id, out var p) ? (p.Track, p.HeardS) : null;
        Vec3 Place() => Other() is { } p && Now - p.HeardS < 60 ? p.Track.At(Now) : w.Target;
        var post = RelayPost(Place());
        long before = Relayed;
        double heardS = double.NaN, backS = double.NaN;
        Climb(post, 70);
        _steps.Add(new("Relay", () => _body.Go("FleetRelay", Ring(post, 15, 8, 0), 6, 4, true), () =>
        {
            double since = Now - _stepStart;
            if (Other() is { } other && Now - other.HeardS < 10)
            {
                heardS = Now;
                if (other.Track.SeeksGround) backS = double.NaN; else if (double.IsNaN(backS)) backS = Now;
            }
            if (since > 40 && Now - backS > 30) { EndWork("Completed", "LINK_BACK", new() { ["passedOn"] = (Relayed - before).ToString(CultureInfo.InvariantCulture) }); return true; }
            if (since > 90 && !(Now - heardS < 90)) { EndWork("Failed", "NOT_HEARD_FROM_HERE"); return true; }
            if (Every("relay-post", 10) && RelayPost(Place()) is var next && Flat(next - post) > 60)
            {
                post = next;
                _body.Go("FleetRelay", Ring(post, 15, 8, 0), 6, 4, true);
            }
            return since > 600;
        }, 700));
        _steps.Add(new("Relayed", () => EndWork("Completed", "RELAYED", new() { ["passedOn"] = (Relayed - before).ToString(CultureInfo.InvariantCulture) }), () => true));
    }

    // ---- To measure a passage ----

    /// <summary>
    /// Along the wreck of a bridge, in legs that each look at it. From the echoes of the own sonar follows where the widest gap is. Boats may use it as soon as
    /// the word of it reaches them.
    /// </summary>
    private void PlanSounding(SupportCall c)
    {
        double ax = Number(c.With ?? [], "alongX", 1), ay = Number(c.With ?? [], "alongY", 0), half = Number(c.With ?? [], "half", 40);
        double side = Math.Sign((_body.Position.X - c.X) * -ay + (_body.Position.Y - c.Y) * ax);
        if (side == 0) side = 1;
        Vec3 At(double u, double d) => new(c.X + ax * u - ay * side * d, c.Y + ay * u + ax * side * d, -1.2);
        var map = Ways();
        bool Wet(double u, double d) => At(u, d) is var p && map.Free(p.X, p.Y);
        double first = -half, last = half;
        while (first < 0 && !Wet(first, 16)) first += 2;
        while (last > 0 && !Wet(last, 16)) last -= 2;
        if (last - first < 12) { EndWork("Failed", "NO_WATER"); return; }
        if (Math.Sign((_body.Position.X - c.X) * ax + (_body.Position.Y - c.Y) * ay) > 0) (first, last) = (last, first);
        double step = Math.Sign(last - first) * 13;
        var legs = new List<Vec3>();
        bool near = false;
        for (double u = first; Math.Sign(last - u) == Math.Sign(step) || Math.Abs(last - u) < 1; u += step, near = !near) legs.Add(At(u, near && Wet(u, 12) ? 12 : 23));
        legs.Add(At(last, 12));
        _steps.Add(new("WayToPassage", () => { }, () => Travel("WayToPassage", legs[0] with { Z = -0.2 }, 3) switch { Going.There => true, Going.NoWay => NoWay(), _ => false }, 1800, false));
        double seenFrom = double.PositiveInfinity, seenTo = double.NegativeInfinity;
        // Down there nobody may hear it. After each stretch it comes up, tells how far it is, and hears whether the work is still its own.
        for (int i = 0; i < legs.Count; i += 2)
        {
            var stretch = legs.GetRange(i, Math.Min(2, legs.Count - i));
            _steps.Add(Height("Submerge", () => -1.2, 120));
            int tries = 0;
            _steps.Add(new("Sound", () =>
            {
                _legSpeed = 0.5;
                tries++;
                // What it has just found may lie on its way. It keeps clear of it and looks from farther off.
                _body.Go("FleetSound", [.. stretch.Select(q =>
                {
                    double u = (q.X - c.X) * ax + (q.Y - c.Y) * ay, d = Math.Abs((q.X - c.X) * -ay + (q.Y - c.Y) * ax);
                    while (d < 40 && _echoes.Any(e => e.Hits >= 3 && Flat(e.P - At(u, d)) < e.R + _ability.RadiusM + 4)) d += 2;
                    return At(u, d);
                })], 2, 0.5, false);
            }, () =>
            {
                double u = (_body.Position.X - c.X) * ax + (_body.Position.Y - c.Y) * ay;
                (seenFrom, seenTo) = (Math.Min(seenFrom, u), Math.Max(seenTo, u));
                if (_body.CompletedLegs > _legsBefore) return true;
                if (tries < 4 && Now - _stepStart < 300) return false;
                Note("leaves out a part of the passage that it cannot get to");
                return true;
            }, 400));
            _steps.Add(Height("SurfaceToReport", () => -0.12, 120));
            _steps.Add(new("Report", () => ReportWork("Active", "Report"), () => GroundHeardS > _stepStart || Now - _stepStart > 12, 30));
        }
        _steps.Add(new("Judge", () =>
        {
            // A gap counts only where the sonar has looked.
            double begin = Math.Max(Math.Min(first, last), seenFrom - 8), end = Math.Min(Math.Max(first, last), seenTo + 8);
            var walls = _echoes.Where(e => e.Hits >= 4 && e.Explained is null && e.V.Length < 0.45).Select(e => (U: (e.P.X - c.X) * ax + (e.P.Y - c.Y) * ay, D: Math.Abs((e.P.X - c.X) * -ay + (e.P.Y - c.Y) * ax), e.R)).Where(e => e.D < 11 && e.U > begin - 4 && e.U < end + 4).OrderBy(e => e.U).ToArray();
            double open = begin, best = 0, middle = 0;
            foreach (var (u, _, r) in walls.Append((U: end, D: 0.0, R: 0.0)))
            {
                double free = u - r - open;
                if (free > best) (best, middle) = (free, open + free / 2);
                open = Math.Max(open, u + r);
            }
            var gap = At(middle, 0);
            var result = new Dictionary<string, string> { ["verdict"] = best >= 9 ? "clear" : "blocked", ["x"] = N(gap.X, "0.0"), ["y"] = N(gap.Y, "0.0"), ["width"] = N(best, "0.0"), ["echoes"] = walls.Length.ToString(CultureInfo.InvariantCulture) };
            if (best >= 9) Notice("clear", "surface", gap.X, gap.Y, best / 2, best);
            EndWork("Completed", result["verdict"].ToUpperInvariant(), result);
        }, () => true));
        bool NoWay() { EndWork("Failed", "NO_WAY"); return true; }
    }

    // ---- What the own sensors say ----

    /// <summary>The picture of a look at somebody becomes one report. Others get it once; what they told is never told again as an own look.</summary>
    /// <summary>Who stood before the own near camera at a distance from which there is no doubt that it is them.</summary>
    private readonly HashSet<string> _shownNear = new(StringComparer.Ordinal);
    private const double LookedAtM = 23, BankNearM = 2.6;

    private void Saw(Look l)
    {
        double n = l.Count, range = l.RangeM / n, std = Math.Sqrt(Math.Pow(_body.PositionStdM, 2) + Math.Pow(0.4 + 0.02 * range, 2));
        double ratio = LogRatio(l.Sensor == "ground-camera" ? "surface-camera" : l.Sensor, l.Score / n, range, l.HeightM / n) / (CommonErrorShare + (1 - CommonErrorShare) / n);
        var report = new PersonReport($"{_config.VehicleId}-gor-{++_personNumber}", _config.VehicleId, l.Sensor, Math.Round(l.From + LookS / 2, 2), Math.Round(l.At.X, 1), Math.Round(l.At.Y, 1), Math.Round(std, 2), Math.Round(ratio, 3));
        var p = _persons.Add(report, _config.VehicleId);
        if (p is not null && ratio > 0 && l.Sensor == NearCamera && range <= LookedAtM) _shownNear.Add(p.Id);
        if (p is { Looks: 1 }) Note($"sees somebody or something at ({report.X:F0},{report.Y:F0}) with {l.Sensor}");
        if (Shares && p is not null && Every($"person:{p.Id}:{l.Sensor}", 2)) Send("BROADCAST", report, MessagePriority.High);
    }

    private void Tell(PersonTracker.Person p, string sensor, double ratio, bool supplied)
    {
        var (x, y) = p.At(Now);
        var report = new PersonReport($"{_config.VehicleId}-gor-{++_personNumber}", _config.VehicleId, sensor, Math.Round(Now, 2), Math.Round(x, 1), Math.Round(y, 1), Math.Round(Math.Max(1, p.StdAt(Now)), 2), ratio) { Supplied = supplied };
        _persons.Add(report, _config.VehicleId);
        if (Shares) Send("BROADCAST", report, MessagePriority.High);
    }

    private double _lookFrom = double.NaN;
    private bool _lookHit;

    private void SenseRelief(FleetReturnV1[] returns, string[] swept, (Vec3 Position, double Yaw) pose, double at, Func<FleetReturnV1, Vec3> place)
    {
        foreach (var r in returns)
            if (r.Kind is "landslide" or "bridge-down")
            {
                var p = place(r);
                string key = $"{r.Kind}:{Math.Round(p.X / 6)}:{Math.Round(p.Y / 6)}";
                var (sum, hits, _) = _changes.GetValueOrDefault(key);
                _changes[key] = (sum + p, hits + 1, at);
                if (hits + 1 >= 2) { var m = (sum + p) * (1.0 / (hits + 1)); Notice(r.Kind == "landslide" ? "blocked" : "bridge-down", "land", m.X, m.Y, r.Kind == "landslide" ? 4 : 10); }
            }
        if (_work is { Cover: { } cover } && swept.Contains(NearCamera))
            cover.Frame((x, y) =>
            {
                double dx = x - pose.Position.X, dy = y - pose.Position.Y, d = Math.Sqrt(dx * dx + dy * dy);
                // The pictures of one look share the same light and angle, so each of them counts for less than its own chance.
                return d > 38 || d > 1.5 && Math.Abs(Norm(Math.Atan2(dy, dx) * 180 / Math.PI - pose.Yaw)) > 40 || !InSight(pose.Position, x, y) ? 0 : 0.45 * (0.92 - 0.5 * d / 45) * SightShare(45);
            });
        if (_work is not { Absence: { } absence } w || !swept.Contains(NearCamera)) return;
        double far = Math.Min(20, 20 * SightShare(45));
        bool InView(Vec3 spot)
        {
            double dx = spot.X - pose.Position.X, dy = spot.Y - pose.Position.Y, d = Math.Sqrt(dx * dx + dy * dy);
            return d < 1.5 || d < far && Math.Abs(Norm(Math.Atan2(dy, dx) * 180 / Math.PI - pose.Yaw)) < 38;
        }
        if (double.IsNaN(_lookFrom) || at - _lookFrom > LookS + 2) (_lookFrom, _lookHit) = (at, false);
        absence.Frame(InView);
        _lookHit |= returns.Any(r => r.Sensor == NearCamera && r.Kind == "mark" && r.Score > 0 && Flat(place(r) - w.Target) < AbsenceEvidence.ReachM(w.TargetStdM));
        if (at - _lookFrom < LookS) return;
        absence.EndLook(!_lookHit);
        _lookFrom = double.NaN;
    }

    /// <summary>What stands in the way and is on no chart closes that place for all who go there.</summary>
    private void FindBlocks()
    {
        if (_ability.PoweredLift || !Every("blocks", 1)) return;
        foreach (var e in _echoes)
            if (e.Hits >= 6 && e.R > 0.8 && e.Explained is null && e.V.Length < 0.3 && Now - e.First > 1.5 && Now - e.Last < 2)
            {
                if (_ability.ControlsHeight) continue;
                int before = _ways.Count;
                Notice("blocked", Rolls ? "land" : "surface", e.P.X, e.P.Y, e.R + 0.4);
                if (_ways.Count > before && Rolls && _work is { Kind: "deliver" }) _wantsScout = Now;
            }
    }

    // ---- To ask others ----

    private double _wantsScout = -1;
    private int _callNumber;

    /// <summary>
    /// What a vehicle cannot see itself it asks others for: whether the way around a landslide is open, or where a boat has drifted to. Nobody tells it to ask,
    /// and nobody has to come.
    /// </summary>
    private void AskForSupport()
    {
        if (_desk is null || _work is not { } w || !_body.KnowsPlace) return;
        if (_wantsScout > 0 && Now - _wantsScout > 3)
        {
            _wantsScout = -1;
            if (Rolls && w.Kind == "deliver" && !_desk.Cases.Any(c => c.IsOpen && c.Call.Kind == "scout") && Entry(w.Target, w.TargetStdM).At is { } goal && To(goal.X, goal.Y).Path(_body.Position.X, _body.Position.Y) is { } path)
            {
                var way = new List<Vec3> { _body.Position };
                way.AddRange(path.Select(p => new Vec3(p.X, p.Y, 0)));
                double length = way.Zip(way.Skip(1), (a, b) => Flat(b - a)).Sum();
                if (length > 150)
                {
                    int skip = Math.Max(1, (int)Math.Ceiling(way.Count / 14.0));
                    var few = way.Where((_, i) => i % skip == 0 || i == way.Count - 1).ToArray();
                    var middle = few[few.Length / 2];
                    _desk.Open(Now, new($"{_config.VehicleId}-kesif-{++_callNumber}", 0, _config.VehicleId, "scout", Math.Round(middle.X, 1), Math.Round(middle.Y, 1), 0, 0, Math.Round(Math.Min(0.95, w.Urgency), 2), 0, Now + 240)
                    { With = new() { ["for"] = w.Id, ["way"] = string.Join(';', few.Select(p => $"{N(p.X, "0")},{N(p.Y, "0")}")) } });
                    Note($"asks for a look at {length:F0} m of way around the slide");
                }
            }
        }
        if (w.Kind == "deliver" && !Rolls && Sought(w) is { Supplied: false } person && person.LogOdds >= PersonTracker.Likely && (person.SpeedMps > 0.12 || person.StdAt(Now) > 15) && person.StdAt(Now) > 8 && !_desk.Cases.Any(c => c.IsOpen && c.Call.Kind == "track") && Every("ask-track", 60))
        {
            var (x, y) = person.At(Now);
            _desk.Open(Now, new($"{_config.VehicleId}-izle-{++_callNumber}", 0, _config.VehicleId, "track", Math.Round(x, 1), Math.Round(y, 1), 0, Math.Round(person.StdAt(Now), 1), Math.Round(Math.Min(0.95, w.Urgency), 2), 0, Now + 200) { With = new() { ["for"] = w.Id } });
            Note("asks for somebody who keeps the drifting boat in sight");
        }
    }

    // ---- Energy at the own place ----

    private bool _chargesAtHome;
    private double _besideSince;

    /// <summary>On its pad at the station an aircraft takes what the charger gives. With enough in the battery it is ready again.</summary>
    private void ChargeAtHome()
    {
        bool stands = _config.HomeChargerW > 0 && _body.GearLoaded && AtHome && (_work is null || _work.Kind == "return");
        double full = _body.RemainingWh / _body.InitialWh;
        _chargesAtHome = stands && full < (_chargesAtHome ? 0.97 : 0.93);
        if (_chargesAtHome) _orders.Add("charge"); else if (stands) _orders.Remove("charge");
        // It came down beside the charger, because its place was not known well enough then. Now it is: over to the charger with a hop.
        bool beside = _config.HomeChargerW > 0 && _body.GearLoaded && _body.ChargingW <= 0 && _work is null && _next is null && _docking is null && full < 0.93 && Flat(_body.Position - new Vec3(_config.Home.X, _config.Home.Y, 0)) is > 3.3 and < 15;
        if (!beside || !_body.KnowsPlace || _body.PositionStdM > 1.2) _besideSince = Now;
        else if (Now - _besideSince > 15 && Every("hop", 90)) { Note("stands beside the charger: hops over to it"); GoHome(); }
        // Home and at the charger the emergency is over. What the battery allows from now on is judged call by call.
        if (_emergency == "ENERGY_RETURN" && stands && _body.RemainingWh > ReserveWh + 0.04 * _body.InitialWh) { _emergency = null; Note("is home at the charger: takes calls again as far as the battery goes"); }
    }

}
