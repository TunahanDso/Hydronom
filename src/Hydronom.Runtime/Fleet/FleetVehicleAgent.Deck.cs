using System.Globalization;
using Hydronom.Contracts;
using Hydronom.Core.Communication;
using Hydronom.Core.Domain;
using Hydronom.Core.Fleet.Operation;

namespace Hydronom.Runtime.Fleet;

/// <summary>Energy from boat to aircraft: the decision for it, the meeting, the landing on a deck that moves, the current and the way back into the work.</summary>
public sealed partial class FleetVehicleAgent
{
    // ---- Both sides ----

    /// <summary>The one that this vehicle meets on purpose. It is no obstacle.</summary>
    private string? Partner => _docking?.Boat ?? _carrying?.Aircraft ?? Left;
    /// <summary>A meeting that ended in the air leaves the aircraft a few metres above the boat. Until it is well away the boat is no sudden obstacle under it, but what it just came from.</summary>
    private string? Left => _lastDocking is { LeftInAir: true } d && Now - _lastDockingAt < 40 && _ability.PoweredLift && Up < SearchUpM - 2 ? d.Boat : null;
    private const double GearMarginM = 0.35, WordFreshS = 3, CurrentWordS = 10;

    public string? DockingState => _docking?.Process.State?.ToString();

    /// <summary>It is about to land on a boat, or an aircraft is about to land on it.</summary>
    public bool Docks => _docking is not null || _carrying is not null;

    public FleetDockingV1? DescribeDocking()
    {
        static double R(double v, int d = 2) => Math.Round(v, d);
        if (_carrying is { } c)
            return new(c.CallId, _config.VehicleId, c.Aircraft, "boat", c.State, R(c.Since, 1), 0, c.Word?.Want ?? "", c.Reason, null, null, null, null, R(TurnRateDegS()), R(Math.Abs(_body.RollDeg)), R(Math.Abs(_body.PitchDeg)), R(GivenWh(c)), null, null);
        if ((_docking ?? _lastDocking) is not { } d) return null;
        return new(d.Process.CallId, d.Boat, _config.VehicleId, "aircraft", d.Process.State?.ToString() ?? "", R(d.Process.Steps.Count > 0 ? d.Process.Steps[^1].AtS : 0, 1), d.Process.Attempts, d.Want, d.Process.Steps.Count > 0 ? d.Process.Steps[^1].Reason : "",
            d.Seen ? R(d.OffM) : null, d.Seen ? R(d.RelMps) : null, d.Seen ? R(d.UpM) : null, d.Track.Looks(Now), d.Beacon?.YawRateDegS, d.Beacon?.RollDeg, d.Beacon?.PitchDeg, R(d.Beacon?.GivenWh ?? 0),
            [.. d.Options.Select(o => new FleetEnergyOptionV1(o.Kind, o.Possible, o.Reason, double.IsFinite(o.ReadyInS) ? R(o.ReadyInS, 0) : null, R(o.EnergyWh, 1), R(o.GainWh, 1)))],
            [.. d.Process.Steps.Select(s => new FleetDockStepV1(R(s.AtS), s.State.ToString(), s.Reason, s.Figures))]);
    }

    private double TurnRateDegS()
    {
        for (int i = _trail.Count - 1; i >= 0; i--)
            if (Now - _trail[i].At >= 0.8) return Norm(_body.YawDeg - _trail[i].Yaw) / (Now - _trail[i].At);
        return 0;
    }

    private bool ReceiveDeck(HydronomEnvelope envelope)
    {
        if (envelope.Payload is DeckBeacon b) { if (envelope.TargetNodeId == _config.VehicleId) HearBoat(b); return true; }
        if (envelope.Payload is DeckRequest r) { if (envelope.TargetNodeId == _config.VehicleId) HearAircraft(r); return true; }
        return false;
    }

    // ---- The aircraft ----

    private sealed class Docking
    {
        public required DockProcess Process;
        public string Boat = "", Phase = "Ask", Want = "come";
        public readonly DeckTrack Track = new();
        public DeckBeacon? Beacon;
        public double BeaconAt = double.NegativeInfinity, TargetWh, SentAt = -1, PhaseAt, GoodAt = -1, UpM, OffM, RelMps, FromUpM, YawDeg, NoCurrentAt = -1, LightAt = -1, BoatInS, ChargeFromWh;
        public int Tries;
        public bool Seen, OnDeck, LeftInAir;
        public string? Leave, GivesUp;
        public Vec3 Place;
        public EnergyOption[] Options = [];
        public bool Hears(double now) => now - BeaconAt < WordFreshS;
    }

    private const int MostTries = 3;
    /// <summary>What asking, meeting and three attempts to land may cost.</summary>
    private const double MeetingWh = 40;
    private const double SpareForWorkWh = 30;
    /// <summary>Heights above the deck: where the marker is looked for, where the vehicle waits for the word of the boat, and below which it no longer goes up again.</summary>
    private const double SearchUpM = 12, WaitUpM = 4, CommitUpM = 0.9;
    private const double WaitOffM = 0.35, WaitRelMps = 0.3, DownMps = 0.4, AbortOffM = 0.5, AbortRelMps = 0.6, AbortDarkS = 0.6;

    private Docking? _docking, _lastDocking;
    private double _energyNotBefore, _lastDockingAt;
    private (Vec3 At, double Urgency, double NeedsWh, double HeardS)? _missed;
    private (SupportCall Call, double UntilS)? _recallAfter;
    /// <summary>The own way added up from the speed. It does not jump when a satellite fix corrects the place, so a deck in sight does not jump either.</summary>
    private Vec3 _odometer;
    private readonly List<(double At, Vec3 P)> _odoTrail = [];

    private double MovingW => Math.Max(Energy.MeasuredMovingW, NominalPowerW());
    /// <summary>What the battery will have when the work that is queued begins.</summary>
    private double BatteryAheadWh => _docking is { } d && d.Phase != "Ask" ? Math.Max(_body.RemainingWh, d.TargetWh) : _body.RemainingWh;

    private void KeepOdometer(double dt)
    {
        _odometer += _body.Velocity with { Z = 0 } * dt;
        _odoTrail.Add((Now, _odometer));
        if (_odoTrail.Count > 100) _odoTrail.RemoveRange(0, 40);
    }

    private Vec3 OdometerAt(double at)
    {
        for (int i = _odoTrail.Count - 1; i >= 0; i--) if (_odoTrail[i].At <= at + 0.026) return _odoTrail[i].P;
        return _odometer;
    }

    /// <summary>Somebody in need waits, and what is in the battery now is enough to help and to come back. Then no charger is worth the time.</summary>
    private bool UrgentAndAble() => _queued is { } q && q.Call.Urgency >= 0.7 && Judge(q.Call, true, _body.RemainingWh) is { Possible: true, ReserveAfterWh: >= SpareForWorkWh };

    /// <summary>All ways to have energy for the work that is left, with the time until the vehicle can go on with it.</summary>
    private EnergyOption[] EnergyOptions(SupportOffer? offer, double targetWh)
    {
        Vec3 here = _body.Position, home = new(_config.Home.X, _config.Home.Y, 0), next = _missed is { } m && Now - m.HeardS < 600 ? m.At : here;
        double v = Math.Max(1, _ability.CruiseMps), w = MovingW / 3600, left = _body.RemainingWh;
        EnergyOption By(string kind, Vec3 at, double there, double landS, double chargeW, double mostWh)
        {
            double arrives = left - (there + landS) * w, after = Flat(next - at) / v + 25;
            // Both plans bring the same energy to the next work. The one that charges nearer to it needs less.
            double wants = Math.Min(targetWh + after * w, 0.95 * _body.InitialWh), gain = Math.Min(Math.Max(0, wants - arrives), mostWh);
            if (arrives < ReserveWh) return new(kind, false, $"ARRIVES_WITH_{N(arrives, "0")}", double.PositiveInfinity, left - arrives, 0);
            if (chargeW <= 0) return new(kind, false, "NO_CHARGER", double.PositiveInfinity, left - arrives, 0);
            if (gain < Math.Min(25, 0.5 * (wants - arrives))) return new(kind, false, $"GIVES_ONLY_{N(gain, "0")}", double.PositiveInfinity, left - arrives, gain);
            return new(kind, true, "", there + landS + gain / chargeW * 3600 + after, left - arrives, gain);
        }
        var all = new List<EnergyOption> { By("base", home, Flat(home - here) / v, 45, _config.HomeChargerW, double.PositiveInfinity) };
        if (offer?.With is { } with)
        {
            var at = new Vec3(Number(with, "x", here.X), Number(with, "y", here.Y), 0);
            double there = Math.Max(offer.ArrivesInS, Flat(at - here) / v), back = Flat(home - at) / v + 50;
            // If the landing fails, what is left still has to take the vehicle home from there.
            double fallback = left - (there + 150 + back) * w - ReserveWh;
            all.Add(fallback < 0 ? new("boat", false, $"NO_WAY_BACK_{N(-fallback, "0")}_SHORT", double.PositiveInfinity, (there + 60) * w, 0)
                : by(at, there, Number(with, "powerW", 0), Number(with, "giveWh", 0)));
            EnergyOption by(Vec3 p, double s, double power, double most) => By("boat", p, s, 60, power, most);
        }
        else all.Add(new("boat", false, offer is null ? "NOBODY_OFFERS" : offer.Reason, double.PositiveInfinity, 0, 0));
        bool another = _peers.Any(p => p.Value.Track.Medium == "air" && !p.Key.StartsWith("contact:", StringComparison.Ordinal) && Now - p.Value.HeardS < 60);
        all.Add(new("handover", false, another ? "NOT_ASKED" : "NO_OTHER_AIRCRAFT", double.PositiveInfinity, 0, 0));
        double free = left - ReserveWh - SafeReturn().EnergyWh, needs = _missed?.NeedsWh ?? 0;
        all.Add(new("less", false, _missed is null ? "NO_WORK_WAITS" : $"HAS_{N(free, "0")}_NEEDS_{N(needs, "0")}", double.PositiveInfinity, 0, 0));
        all.Add(new("stop", true, "", 20000, SafeReturn().EnergyWh, 0));
        return [.. all];
    }

    /// <summary>After its work, with too little for the next one, an aircraft asks for energy near to where it is, unless its own place is as good.</summary>
    private void AskForEnergy()
    {
        if (_relief != "Energy" || !_ability.PoweredLift || _desk is null) return;
        if (_docking is { Phase: "Ask" } d) { FollowAsk(d); return; }
        if (_docking is not null || _emergency is not null || _recalled || _queued is not null || Up < 5 || Now < _energyNotBefore || !_body.KnowsPlace) return;
        var home = new Vec3(_config.Home.X, _config.Home.Y, 0);
        if (_body.RemainingWh > 0.7 * _body.InitialWh || Flat(home - _body.Position) < 60) return;
        if (Busy)
        {
            // In a long search it asks while there is still enough to go home in case nobody can help or the landing fails.
            double back = SafeReturn().EnergyWh;
            if (_work!.Kind is not ("sweep" or "search" or "scout") || _body.RemainingWh - back - PlanningReserve(back) > MeetingWh) return;
            _missed = (_body.RemainingRoute is { Count: > 0 } on ? on[0] with { Z = 0 } : _body.Position with { Z = 0 }, _work.Urgency, 0, Now);
        }
        else if (_work is { Kind: not "local" } || _work is null && (_idleSince < 0 || Now - _idleSince < 3)) return;
        _energyNotBefore = Now + 240;
        double target = Math.Min(0.9 * _body.InitialWh, Math.Max(0.75 * _body.InitialWh, (_missed?.NeedsWh ?? 0) + 15));
        string id = $"{_config.VehicleId}-enerji-{++_callNumber}";
        var next = _missed is { } m && Now - m.HeardS < 600 ? m.At : _body.Position;
        var p = _body.Position;
        _docking = new() { Process = new(id, "", _config.VehicleId), TargetWh = target, PhaseAt = Now, ChargeFromWh = _body.RemainingWh };
        _docking.Process.Changed = s => Note(string.Create(CultureInfo.InvariantCulture, $"dock {s.State}{(s.Reason.Length > 0 ? " " + s.Reason : "")}{(s.Figures is { } f ? " " + string.Join(' ', f.Select(q => $"{q.Key}={q.Value:0.##}")) : "")}"));
        _docking.Process.To(Now, DockState.SupportRequested, "", new() { ["storedWh"] = Math.Round(_body.RemainingWh, 1), ["targetWh"] = Math.Round(target, 1) });
        _docking.Options = EnergyOptions(null, target);
        _desk.Open(Now, new(id, 0, _config.VehicleId, "charge", Math.Round(p.X, 1), Math.Round(p.Y, 1), 0, 2, Math.Round(Math.Clamp(_missed?.Urgency ?? 0.5, 0.5, 0.9), 2), 0, Now + 1500)
        {
            With = new()
            {
                ["nextX"] = N(next.X, "0"), ["nextY"] = N(next.Y, "0"), ["storedWh"] = N(_body.RemainingWh, "0.0"), ["wantWh"] = N(target - _body.RemainingWh, "0.0"), ["massKg"] = N(_ability.MassKg, "0.0"),
                ["gearM"] = N(_ability.GearM), ["speedMps"] = N(_ability.CruiseMps, "0.0")
            }
        });
    }

    private void FollowAsk(Docking d)
    {
        void Over(string reason)
        {
            d.Process.To(Now, DockState.Rejected, reason);
            CloseDocking();
            if (_work is null && !_recalled) GoHome();
        }
        if (_desk!.Find(d.Process.CallId) is not { } c) { Over("NOT_KNOWN"); return; }
        if (c.Offers.Count > 0) d.Process.To(Now, DockState.FeasibilityEvaluation, "", new() { ["offers"] = c.Offers.Count(o => o.Possible) });
        if (!c.IsOpen) { Over(c.Reason); return; }
        if (_recalled || _emergency is not null || Busy && _work!.Kind is not ("sweep" or "search" or "scout")) { _desk.Cancel(Now, c, "NOT_NEEDED"); Over(_emergency ?? (_recalled ? "RECALLED" : "OTHER_WORK")); return; }
        if (c.Taken is { With: { } with } taken)
        {
            d.Place = new(Number(with, "x", 0), Number(with, "y", 0), 0);
            d.Process.To(Now, DockState.RendezvousProposed, "", new() { ["x"] = d.Place.X, ["y"] = d.Place.Y, ["inS"] = taken.ArrivesInS, ["giveWh"] = Number(with, "giveWh", 0) });
            if (c.State is SupportState.Accepted or SupportState.Assigned or SupportState.EnRoute or SupportState.Assisting)
            {
                (d.Boat, d.BoatInS) = (taken.Helper, taken.ArrivesInS);
                d.Process.To(Now, DockState.RendezvousAccepted, "by " + taken.Helper);
                if (_work is { } left) EndWork(left.Kind == "local" ? "Cancelled" : "Failed", "MEETS_" + taken.Helper);
                Local("charge", () => { d.Phase = "Go"; d.PhaseAt = Now; _steps.Add(new("Rendezvous", () => { }, () => Dock(d), 3000, false)); });
                _work!.EndsAtS = Now + taken.ArrivesInS + taken.WorkS + 90;
                _work.Target = d.Place;
                return;
            }
        }
        if (Now - c.OpenedS > 20) { _desk.Cancel(Now, c, "NOBODY_NEAR"); Over("NOBODY_NEAR"); }
    }

    private void CloseDocking()
    {
        if (_docking is null) return;
        _docking.LeftInAir = _ability.PoweredLift && Up > 1.5 && !_body.GearLoaded;
        (_lastDocking, _lastDockingAt, _docking) = (_docking, Now, null);
        _deckZ = null;
    }

    /// <summary>The work ended, for whatever reason. The boat must know that nobody comes any more.</summary>
    private void LeaveDocking(string reason)
    {
        if (_docking is not { } d || d.Phase == "Ask") return;
        // It left the meeting of its own will, for somebody who cannot wait. The boat did nothing wrong, and may be asked again.
        bool leaves = reason == "URGENT_CALL";
        if (leaves) { d.Process.To(Now, DockState.Aborted, reason); d.Process.To(Now, DockState.MissionResumed, _queued?.Call.CallId ?? ""); }
        if (!d.Process.Over) { if (!d.Process.To(Now, DockState.EmergencyRecovery, reason)) { d.Process.To(Now, DockState.Aborted, reason); d.Process.To(Now, DockState.EmergencyRecovery, reason); } }
        // What stopped it once, for example a dark camera, stops it a few minutes later as well.
        if (!leaves) _energyNotBefore = Math.Max(_energyNotBefore, Now + 600);
        d.Want = "off";
        Ask(d);
        if (_desk?.Find(d.Process.CallId) is { IsOpen: true } c) _desk.Cancel(Now, c, reason);
        CloseDocking();
    }

    private void HearBoat(DeckBeacon b)
    {
        if (_docking is not { } d || b.CallId != d.Process.CallId || d.Beacon is { } old && old.AtS >= b.AtS) return;
        (d.Beacon, d.BeaconAt) = (b, b.AtS);
        var place = OdometerAt(b.AtS) + new Vec3(b.X - _body.Position.X, b.Y - _body.Position.Y, 0) + _body.Velocity with { Z = 0 } * (Now - b.AtS);
        d.Track.Hear(b.AtS, place with { Z = b.DeckZ }, new(b.East, b.North, 0), b.YawDeg, b.YawRateDegS, 1.4 * Math.Max(0.5, b.StdM));
    }

    private void SeeDeck(FleetReturnV1 r, (Vec3 Position, double Yaw) pose, double at, Vec3 place)
    {
        if (_docking is not { Phase: not "Ask" } d || r.Label != d.Boat) return;
        d.Seen = true;
        d.Track.Look(at, OdometerAt(at) + new Vec3(place.X - pose.Position.X, place.Y - pose.Position.Y, 0) with { Z = place.Z }, pose.Yaw + (r.TurnDeg ?? 0), 0.06 + 0.015 * r.RangeM);
    }

    private void Ask(Docking d)
    {
        d.SentAt = Now;
        Send(d.Boat, new DeckRequest(d.Process.CallId, _config.VehicleId, Math.Round(Now, 2), d.Process.State?.ToString() ?? "", d.Want, Math.Round(_body.RemainingWh, 1), Math.Round(Math.Max(0, d.TargetWh - _body.RemainingWh), 1),
            Math.Round(d.OffM, 2), Math.Round(d.RelMps, 2), Math.Round(d.UpM, 2)), MessagePriority.High);
    }

    /// <summary>Twenty times a second: the rotors get the place of the deck as it is now.</summary>
    private void SteerOverDeck()
    {
        if (_docking is not { } d || !d.Track.Known || d.Phase is not ("Localize" or "Track" or "Descend" or "TakeOff" or "GoUp")) return;
        var deck = d.Track.At(Now);
        var rel = deck - _odometer;
        (d.OffM, d.UpM) = (Flat(rel), _body.Position.Z - deck.Z);
        d.RelMps = Flat(d.Track.VelocityMps - _body.Velocity);
        double up = d.Phase switch
        {
            "Localize" => SearchUpM, "Track" => WaitUpM, "TakeOff" => 11, "GoUp" => SearchUpM,
            _ => Math.Max(PressDownM, d.FromUpM - DownMps * (Now - d.PhaseAt))
        };
        // Height is kept until the deck is below. Whoever comes from the side does not go down beside it.
        if (d.Phase == "Track" && d.OffM > 2.5) up = Math.Max(up, Math.Min(SearchUpM, d.UpM));
        // The nose into the wind: there the pusher holds against it and the rotors stay nearly level.
        if (_bulletin is { } air && Math.Sqrt(air.WindEastMps * air.WindEastMps + air.WindNorthMps * air.WindNorthMps) > 1 && d.Phase is "Localize" or "Track") d.YawDeg = Math.Atan2(-_bulletin!.WindNorthMps, -_bulletin.WindEastMps) * 180 / Math.PI;
        _body.Follow("FleetDeck", new(_body.Position.X + rel.X, _body.Position.Y + rel.Y, deck.Z + up), d.Track.VelocityMps, d.YawDeg);
        _body.GroundZ = d.OffM < 1.2 ? deck.Z : Math.Max(0, ChartZ(_body.Position.X, _body.Position.Y));
    }

    private bool Dock(Docking d)
    {
        void Enter(string phase, string activity) { (d.Phase, d.PhaseAt, d.GoodAt) = (phase, Now, -1); if (Activity != activity) { Activity = activity; ReportWork("Active", activity); } }
        Dictionary<string, double> Figures() => new() { ["offM"] = Math.Round(d.OffM, 2), ["relMps"] = Math.Round(d.RelMps, 2), ["upM"] = Math.Round(d.UpM, 2), ["looks"] = d.Track.Looks(Now) };
        double inPhase = Now - d.PhaseAt;
        // Up again, and once more from the search height. After three attempts, or with too little for another one, it goes home.
        bool Again(DockState why, string reason)
        {
            d.Process.To(Now, why, reason, Figures());
            d.Want = "come";
            Ask(d);
            var home = new Vec3(_config.Home.X, _config.Home.Y, 0);
            double needs = ReserveWh + (Flat(home - _body.Position) / _ability.CruiseMps + 60 + 75) * MovingW / 3600;
            if (++d.Tries >= MostTries || _body.RemainingWh < needs) d.GivesUp = why == DockState.EnergyInsufficient ? "ENERGY" : $"DOCK_{why}_{reason}";
            // Also after the last attempt it goes up first. Given up at four metres above the boat, the aircraft had no order and the boat right under it.
            Enter("GoUp", "Rendezvous");
            return false;
        }
        double every = d.Phase is "Track" or "Descend" or "Contact" or "Release" ? 0.4 : d.Phase is "Go" ? 3 : 1;
        if (Now - d.SentAt >= every - 1e-6) Ask(d);
        bool heard = d.Hears(Now);
        string boat = d.Beacon?.State ?? "";
        bool inAir = d.Phase is "Go" or "Localize" or "Track" or "GoUp";
        if (inAir)
        {
            if (_desk?.Find(d.Process.CallId) is not { } ask || !ask.IsOpen || !ask.IsHeld) { EndWork("Failed", "BOAT_GAVE_UP"); return false; }
            if (d.Leave is { } leave) { EndWork("Cancelled", leave); return false; }
            // It is judged before the landing. Once a vehicle came down on the deck and went up again at once, because the battery it had was enough all along.
            if (Every("urgent-before-landing", 2) && UrgentAndAble()) { EndWork("Cancelled", "URGENT_CALL"); return false; }
        }
        if (d.Phase == "Descend" && d.UpM > CommitUpM && d.Leave is { } off) { EndWork("Cancelled", off); return false; }
        switch (d.Phase)
        {
            case "Go":
            {
                d.Process.To(Now, DockState.Approaching);
                var goal = d.Beacon is { } b && heard && Flat(new Vec3(b.X, b.Y, 0) - d.Place) < 60 && b.State != "coming" ? new Vec3(b.X, b.Y, 0) : d.Place;
                double z = Math.Max(RidgeZ(_body.Position, goal) + 20, SearchUpM + 1);
                if (Flat(goal - _body.Position) > 12)
                {
                    if (_body.LegName != "FleetRendezvous" || !_body.HasLeg || Flat(_body.RemainingRoute.LastOrDefault() - goal) > 8) _body.Go("FleetRendezvous", [new(goal.X, goal.Y, z)], 6, null, false);
                }
                else
                {
                    if (_body.LegName != "FleetMeet" || !_body.HasLeg) _body.Hold("FleetMeet", new(goal.X, goal.Y, z));
                    if (heard && boat is "open" or "wait" or "clear") { Enter("Localize", "Rendezvous"); return false; }
                }
                if (inPhase > d.BoatInS + 180) { d.Process.To(Now, heard ? DockState.Aborted : DockState.CommunicationLost, "BOAT_NOT_THERE"); EndWork("Failed", "BOAT_NOT_THERE"); }
                return false;
            }
            case "GoUp":
                if (d.GivesUp is { } lost && !d.Track.Known) EndWork("Failed", lost);
                else if (inPhase > 4 && (d.UpM > SearchUpM - 4 || inPhase > 20)) { if (d.GivesUp is { } end) EndWork("Failed", end); else Enter("Localize", "Rendezvous"); }
                return false;
            case "Localize":
                d.Process.To(Now, DockState.RelativeLocalization, "", d.Tries > 0 ? new() { ["attempt"] = d.Tries + 1 } : null);
                if (!d.Track.Known) return heard || inPhase < 10 ? false : Again(DockState.CommunicationLost, "NO_BEACON");
                // Without a word from the boat nobody goes down. The aircraft waits above for the radio to come back.
                if (Now - d.BeaconAt > 6) return inPhase > 60 && Again(DockState.CommunicationLost, "BOAT_SILENT");
                if (d.Track.Looks(Now) >= 8 && d.OffM < 5) { d.Process.To(Now, DockState.DeckTracking, "", Figures()); Enter("Track", "DeckTracking"); return false; }
                return inPhase > 45 && Again(DockState.PositionLost, "DECK_NOT_SEEN");
            case "Track":
            {
                bool dark = Now - d.Track.LastLookS > 3;
                if (dark) return Again(DockState.PositionLost, "DECK_OUT_OF_SIGHT");
                if (!heard && Now - d.BeaconAt > 12) return Again(DockState.CommunicationLost, "BOAT_SILENT");
                bool good = d.OffM <= WaitOffM && d.RelMps <= WaitRelMps && Math.Abs(d.UpM - WaitUpM) < 0.6 && d.Track.Looks(Now) >= 8;
                if (!good) { if (d.GoodAt < 0 || d.OffM > AbortOffM || d.RelMps > 2 * WaitRelMps) d.GoodAt = -1; }
                else if (d.GoodAt < 0) d.GoodAt = Now;
                d.Want = d.GoodAt >= 0 && Now - d.GoodAt > 1.5 ? "land" : "come";
                if (good && d.Want == "land" && heard && boat == "clear")
                {
                    d.Process.To(Now, DockState.LandingAuthorized, "", new() { ["deckTurnDegS"] = d.Beacon!.YawRateDegS, ["deckRollDeg"] = d.Beacon.RollDeg, ["deckPitchDeg"] = d.Beacon.PitchDeg });
                    d.FromUpM = d.UpM;
                    Enter("Descend", "Descending");
                    d.Process.To(Now, DockState.Descending, "", Figures());
                    return false;
                }
                return inPhase > 100 && Again(DockState.DeckUnstable, d.Want == "land" ? "NO_CLEARANCE_" + (d.Beacon?.Reason is { Length: > 0 } r ? r : boat) : "NOT_STEADY_ENOUGH");
            }
            case "Descend":
            {
                if (_body.GearLoaded)
                {
                    d.Process.To(Now, DockState.ContactDetected, "", Figures());
                    (d.OnDeck, d.Want, d.LightAt, _deckZ) = (true, "clamp", -1, _body.Position.Z);
                    Enter("Contact", "OnDeck");
                    _body.Clear();
                    Ask(d);
                    return false;
                }
                if (d.UpM > CommitUpM)
                {
                    if (Now - d.Track.LastLookS > AbortDarkS) return Again(DockState.PositionLost, "MARKER_LOST");
                    if (d.OffM > AbortOffM || d.RelMps > AbortRelMps) return Again(DockState.Aborted, d.OffM > AbortOffM ? "OFF_CENTRE" : "TOO_FAST_OVER_DECK");
                    if (!heard) return Again(DockState.CommunicationLost, "BOAT_SILENT");
                    if (boat is not ("clear" or "contact")) return Again(DockState.DeckUnstable, d.Beacon?.Reason is { Length: > 0 } r ? r : "CLEARANCE_WITHDRAWN");
                }
                return inPhase > 30 && Again(DockState.ContactFailed, "NO_CONTACT");
            }
            case "Contact":
                // The rotors stop when the feet carry the vehicle. A deck that falls away under it for a moment is no reason to start them again.
                if (_body.GearLoaded) d.LightAt = -1; else if (d.LightAt < 0) d.LightAt = Now;
                if (heard && boat is "clamped" or "charging") { d.Process.To(Now, DockState.Secured); d.Want = "charge"; Ask(d); Enter("Charge", "Charging"); d.ChargeFromWh = _body.RemainingWh; return false; }
                if (d.LightAt >= 0 && Now - d.LightAt > 1.5 || inPhase > 12) { d.OnDeck = false; _deckZ = null; return Again(DockState.ContactFailed, inPhase > 12 ? "NOT_CLAMPED" : "GEAR_LIGHT"); }
                return false;
            case "Charge":
            {
                _orders.Add("charge");
                bool flows = _body.ChargingW > 1;
                if (flows) { d.NoCurrentAt = -1; d.Process.To(Now, DockState.Charging, "", new() { ["storedWh"] = Math.Round(_body.RemainingWh, 1), ["powerW"] = Math.Round(_body.ChargingW) }); }
                else if (d.NoCurrentAt < 0) d.NoCurrentAt = Now;
                // What waits is worth leaving for as soon as the battery carries all of it with something to spare. Less would only bring the vehicle back here.
                bool full = _body.RemainingWh >= d.TargetWh, urgent = UrgentAndAble();
                bool enough = _body.RemainingWh > ReserveWh + SafeReturn().EnergyWh + 12;
                if (full || urgent || d.Leave is not null && enough)
                {
                    if (d.Process.State == DockState.Charging) d.Process.To(Now, DockState.ChargeCompleted, full ? "" : urgent ? "URGENT_CALL" : d.Leave!, new() { ["storedWh"] = Math.Round(_body.RemainingWh, 1), ["gainedWh"] = Math.Round(_body.RemainingWh - d.ChargeFromWh, 1) });
                    else if (d.Process.State == DockState.Secured) d.Process.To(Now, DockState.ChargingInterrupted, "NO_CURRENT_NEEDED");
                    return Free();
                }
                if (d.NoCurrentAt >= 0 && Now - d.NoCurrentAt > 4)
                {
                    d.Process.To(Now, DockState.ChargingInterrupted, !heard ? "BOAT_SILENT" : d.Beacon?.Reason is { Length: > 0 } r ? r : "NO_CURRENT", new() { ["storedWh"] = Math.Round(_body.RemainingWh, 1) });
                    // A boat that has nothing more to give says so. A silent one may come back.
                    bool ended = heard && d.Beacon?.Reason is "GAVE_ALL" or "OWN_RESERVE";
                    if ((ended || Now - d.NoCurrentAt > 60) && enough) return Free();
                    if (Now - d.NoCurrentAt > 90) { d.Process.To(Now, DockState.EmergencyRecovery, "RIDES_HOME_ON_THE_DECK"); d.NoCurrentAt = Now; }
                }
                return false;
            }
            case "Release":
            {
                bool open = heard && boat == "released";
                // The boat may be out of hearing. The aircraft can open the clamps itself.
                if (!heard && inPhase > 15) _orders.Add("release");
                if (open || !heard && inPhase > 18) { d.Process.To(Now, DockState.TakingOff); _orders.Clear(); d.Want = "off"; d.Track.Forget(); if (d.Beacon is { } b) Rehear(d, b); Enter("TakeOff", "TakingOff"); Ask(d); }
                return false;
            }
            case "TakeOff":
                if (!d.Track.Known && d.Phase == "TakeOff" && inPhase < 0.5) _body.Descend("FleetLeaveDeck", _body.Position with { Z = (_deckZ ?? _body.Position.Z) + 11 });
                double above = _body.Position.Z - (_deckZ ?? 0);
                if (d.Track.Known ? d.UpM > 9 : above > 9)
                {
                    d.OnDeck = false;
                    d.Process.To(Now, DockState.MissionResumed, _queued?.Call.CallId ?? "", new() { ["storedWh"] = Math.Round(_body.RemainingWh, 1), ["gainedWh"] = Math.Round(_body.RemainingWh - d.ChargeFromWh, 1) });
                    Ask(d);
                    // Without energy from the boat it was no charge, whatever the reason was.
                    if (_body.RemainingWh - d.ChargeFromWh > 1) EndWork("Completed", "RECHARGED"); else EndWork("Cancelled", "LEFT_WITHOUT_ENERGY");
                    return false;
                }
                if (inPhase > 30) { d.OnDeck = false; EndWork("Failed", "TAKE_OFF"); }
                return false;
        }
        return false;

        bool Free()
        {
            d.Want = "release";
            _orders.Remove("charge");
            d.Process.To(Now, DockState.ReleaseAuthorized);
            Ask(d);
            Enter("Release", "Release");
            return false;
        }
    }

    /// <summary>On the deck the camera is blind. The last word of the boat begins the track for the way up.</summary>
    private void Rehear(Docking d, DeckBeacon b) => d.Track.Hear(Now, _odometer with { Z = _body.Position.Z }, _body.Velocity with { Z = 0 }, b.YawDeg, 0, 0.3);

    // ---- The boat ----

    private sealed class Carrying
    {
        public string CallId = "", Aircraft = "", State = "coming", Reason = "";
        public Vec3 Place;
        public double Since, ChargedBefore, MayGiveWh, WordAt = double.NegativeInfinity, SteadyAt = -1, SentAt = -1, StoppedAt = -1, EmptyAt = -1;
        public DeckRequest? Word;
        public bool Clamped;
    }

    private Carrying? _carrying;
    private (string CallId, Vec3 Place, double GiveWh)? _promised;
    private const double SteadyTurnDegS = 3, SteadyTiltDeg = 4, SteadySpeedMps = 1.6, ShakyTurnDegS = 8, ShakyTiltDeg = 7;

    private double GivenWh(Carrying c) => Math.Max(0, c.ChargedBefore - _body.ChargedWh);
    private bool CanCharge() => _config.Deck is { PowerW: > 0 } && _relief == "Energy";

    /// <summary>What the boat can give away at a place: more than its reserve and its way home stay with it, and something for the work that may still come.</summary>
    private double SpareWh(Vec3 at)
    {
        double home = SecondsTo(new(_config.Home.X, _config.Home.Y, 0), at) ?? 600;
        return (_body.RemainingWh - ReserveWh - home * MovingW / 3600 - 0.1 * _body.InitialWh) * _config.Deck!.Efficiency;
    }

    private SupportOffer JudgeCharge(SupportCall c, Vec3 from, double wait, double importance)
    {
        SupportOffer No(string reason) => new(c.CallId, c.Revision, _config.VehicleId, reason, 0, 0, 0, 0, 0, 0);
        if (_config.Deck is not { } deck || c.With is not { } with) return No("CANNOT_CHARGE");
        if (_carrying is { } busy && busy.CallId != c.CallId) return No("DECK_TAKEN");
        double gear = Number(with, "gearM", 9), mass = Number(with, "massKg", 999), wants = Number(with, "wantWh", 0), pace = Math.Max(1, Number(with, "speedMps", 5));
        if (Math.Min(deck.LengthM, deck.WidthM) < gear + 2 * GearMarginM + 2 * WaitOffM) return No($"DECK_TOO_SMALL_{N(Math.Min(deck.LengthM, deck.WidthM))}");
        if (mass > deck.MaxLoadKg) return No($"TOO_HEAVY_{N(mass, "0")}_KG");
        if (wait > 60) return No("BUSY");
        if (Now - _carryFailedAt < 180) return No("DECK_NOT_STEADY");
        var other = new Vec3(c.X, c.Y, 0);
        var next = new Vec3(Number(with, "nextX", c.X), Number(with, "nextY", c.Y), 0);
        if (MeetAt(from, other, next, pace) is not { } meet) return No("NO_PLACE_TO_MEET");
        double give = Math.Min(SpareWh(meet.At), wants + 20);
        if (give < 25) return No($"CAN_GIVE_{N(Math.Max(0, give), "0")}_WH");
        double waits = meet.BoatS - meet.OtherS;
        if (waits > 200) return No($"AIRCRAFT_WAITS_{N(waits, "0")}_S");
        double work = 60 + give / (deck.PowerW * deck.Efficiency) * 3600, cost = give / deck.Efficiency + (meet.BoatS + work) * 0.5 * MovingW / 3600;
        _promised = (c.CallId, meet.At, give);
        return new(c.CallId, c.Revision, _config.VehicleId, "", Math.Round(wait + Math.Max(meet.BoatS, meet.OtherS)), Math.Round(work), Math.Round(cost, 1), Math.Round(SpareWh(meet.At) - give, 1), Math.Round(importance, 2), meet.Room)
        { With = new() { ["x"] = N(meet.At.X, "0.0"), ["y"] = N(meet.At.Y, "0.0"), ["giveWh"] = N(give, "0.0"), ["powerW"] = N(deck.PowerW * deck.Efficiency, "0") } };
    }

    /// <summary>Open water that both reach soon and that lies near to the next work of the aircraft.</summary>
    private (Vec3 At, double BoatS, double OtherS, double Room)? MeetAt(Vec3 boat, Vec3 aircraft, Vec3 next, double pace)
    {
        var map = Ways();
        var field = To(boat.X, boat.Y);
        (Vec3 At, double BoatS, double OtherS, double Room)? best = null;
        double least = double.PositiveInfinity;
        void Try(double x, double y)
        {
            if (map.NearestFree(x, y, 24) is not { } q || field.Seconds(q.X, q.Y) is not { } boatS) return;
            var at = new Vec3(q.X, q.Y, 0);
            for (int k = 0; k < 8; k++) if (!map.Free(q.X + 10 * Math.Cos(k * Math.PI / 4), q.Y + 10 * Math.Sin(k * Math.PI / 4))) return;
            int open = Enumerable.Range(0, 12).Count(k => map.FreeLine(q.X, q.Y, q.X + 40 * Math.Cos(k * Math.PI / 6), q.Y + 40 * Math.Sin(k * Math.PI / 6)));
            if (open < 2) return;
            double otherS = Flat(at - aircraft) / pace, room = open / 12.0, value = Math.Max(boatS * 1.15, otherS) + 0.5 * Math.Max(0, boatS - otherS) + Flat(at - next) / pace + 40 * (1 - room);
            if (value < least) (least, best) = (value, (at, boatS * 1.15, otherS, Math.Round(0.6 + 0.4 * room, 2)));
        }
        for (double share = 0; share <= 1.001; share += 0.1) Try(boat.X + share * (aircraft.X - boat.X), boat.Y + share * (aircraft.Y - boat.Y));
        foreach (double r in (double[])[30, 60, 100, 160])
            for (int k = 0; k < 12; k++)
            {
                double a = k * Math.PI / 6;
                Try(aircraft.X + r * Math.Cos(a), aircraft.Y + r * Math.Sin(a));
                Try(boat.X + r * Math.Cos(a), boat.Y + r * Math.Sin(a));
            }
        return best;
    }

    private double _carryFailedAt = double.NegativeInfinity;

    private void HearAircraft(DeckRequest r)
    {
        if (_carrying is not { } c || r.CallId != c.CallId || c.Word is { } old && old.AtS >= r.AtS) return;
        (c.Word, c.WordAt) = (r, r.AtS);
    }

    private void PlanCharge(SupportCall c)
    {
        if (_promised is not { } p || p.CallId != c.CallId)
        {
            if (!JudgeCharge(c, _body.Position, 0, 0).Possible || _promised is not { } anew) { EndWork("Failed", "NO_PLACE_TO_MEET"); return; }
            p = anew;
        }
        _carrying = new() { CallId = c.CallId, Aircraft = c.Caller, Place = p.Place, Since = Now, ChargedBefore = _body.ChargedWh, MayGiveWh = p.GiveWh, WordAt = Now };
        _steps.Add(new("Carry", () => { }, Carry, 3000, false));
    }

    /// <summary>Clear water where the current takes the boat within some seconds without its drives.</summary>
    private bool RoomToDrift(double seconds)
    {
        var map = Ways();
        Vec3 p = _body.Position, v = _body.Velocity;
        double fast = Flat(v);
        for (double t = 0; t <= seconds; t += Math.Max(1, 3 / Math.Max(0.1, fast)))
        {
            var q = p + v * t;
            if (!map.Free(q.X, q.Y) || _echoes.Exists(e => e.Explained is null && e.Hits > 4 && Now - e.Last < 20 && Flat(e.P + e.V * (Now - e.Last + t) - q) < e.R + _ability.RadiusM + 1.5)) return false;
        }
        return true;
    }

    private bool Carry()
    {
        var c = _carrying!;
        var p = _body.Position;
        void Enter(string state, string activity, string reason = "") { (c.State, c.Since, c.Reason) = (state, Now, reason); if (Activity != activity) { Activity = activity; ReportWork("Active", activity); } }
        Dictionary<string, string> Result() => new() { ["givenWh"] = N(GivenWh(c), "0.0") };
        double turn = Math.Abs(TurnRateDegS()), tilt = Math.Max(Math.Abs(_body.RollDeg), Math.Abs(_body.PitchDeg)), speed = Flat(_body.Velocity);
        string want = c.Word?.Want ?? "come";
        int feet = _body.FeetOnDeck;
        bool heard = Now - c.WordAt < CurrentWordS;
        c.Clamped = _body.DeckClamped;
        switch (c.State)
        {
            case "coming":
                switch (Travel("Rendezvous", c.Place, 5))
                {
                    case Going.NoWay: EndWork("Failed", "NO_WAY_TO_MEETING"); return false;
                    case Going.There: Enter("open", "Waits"); break;
                }
                break;
            case "open" or "wait":
                _orders.Add("deck-open");
                if (Flat(p - c.Place) > 25 && Travel("Rendezvous", c.Place, 5) == Going.OnTheWay) break;
                if (want == "land" && Now - c.WordAt < WordFreshS)
                {
                    // Station keeping turns the boat about. For the landing the drives rest and the boat goes with the water, calm and predictable.
                    if (_body.HasLeg) { _body.Clear(); _travel = null; }
                    bool room = RoomToDrift(35), steady = turn < SteadyTurnDegS && tilt < SteadyTiltDeg && speed < SteadySpeedMps && room;
                    c.Reason = steady ? "" : !room ? "NO_ROOM_TO_DRIFT" : turn >= SteadyTurnDegS ? "TURNS" : tilt >= SteadyTiltDeg ? "ROLLS" : "TOO_FAST";
                    if (!steady) { c.SteadyAt = -1; if (!room) { c.State = "wait"; c.Since = Now; Stay("Waits"); } break; }
                    if (c.SteadyAt < 0) c.SteadyAt = Now;
                    if (Now - c.SteadyAt > 1.5) Enter("clear", "DeckClear");
                }
                else
                {
                    c.SteadyAt = -1;
                    if (!_body.HasLeg) Stay("Waits");
                }
                if (Now - c.WordAt > 90) { EndWork("Failed", "NO_WORD_FROM_GUEST"); return false; }
                if (Now - c.Since > 420) { EndWork("Failed", "NOBODY_CAME"); return false; }
                break;
            case "clear":
                _orders.Add("deck-open");
                if (feet > 0 || want == "clamp") { Enter("contact", "OnDeck"); _orders.Add("clamp"); break; }
                bool shaky = turn > ShakyTurnDegS || tilt > ShakyTiltDeg;
                if (shaky || !RoomToDrift(12) || want is not "land" || Now - c.Since > 45)
                {
                    c.SteadyAt = -1;
                    Enter("wait", "Waits", shaky ? turn > ShakyTurnDegS ? "TURNS" : "ROLLS" : want is not "land" ? "" : Now - c.Since > 45 ? "TOOK_TOO_LONG" : "NO_ROOM_TO_DRIFT");
                    Stay("Waits");
                }
                break;
            case "contact":
                _orders.Add("deck-open");
                _orders.Add("clamp");
                if (c.Clamped) { Enter("clamped", "Clamped"); Stay("Carries"); break; }
                if (feet == 0 && Now - c.Since > 3 && want != "clamp") { _orders.Remove("clamp"); Enter("wait", "Waits", "GUEST_LEFT"); Stay("Waits"); }
                else if (Now - c.Since > 15) { _orders.Remove("clamp"); Enter("wait", "Waits", "CLAMPS_DID_NOT_CLOSE"); Stay("Waits"); }
                break;
            case "clamped" or "charging":
                _orders.Remove("clamp");
                if (!c.Clamped) { _orders.Remove("charge"); Enter("wait", "Waits", "CLAMPS_OPEN"); break; }
                if (!_body.HasLeg) Stay("Carries");
                bool reserve = SpareWh(p) < 1, all = GivenWh(c) >= c.MayGiveWh;
                if (want == "charge" && heard && !reserve && !all)
                {
                    _orders.Add("charge");
                    c.Reason = "";
                    if (c.State != "charging" && _body.ChargingW < -1) Enter("charging", "Charging");
                }
                else
                {
                    // The current flows only as long as the aircraft says that it wants it. When the link is gone it stops.
                    _orders.Remove("charge");
                    c.Reason = !heard ? "GUEST_SILENT" : reserve ? "OWN_RESERVE" : all ? "GAVE_ALL" : "";
                    if (c.State == "charging") Enter("clamped", "Clamped", c.Reason);
                }
                if (want == "release")
                {
                    _orders.Remove("charge");
                    if (_body.HasLeg) _body.Clear();
                    bool calm = turn < SteadyTurnDegS && tilt < SteadyTiltDeg && RoomToDrift(20);
                    if (c.SteadyAt < 0 || !calm) c.SteadyAt = calm ? Now : -1;
                    if (calm && Now - c.SteadyAt > 1 || Now - c.Since > 60 && tilt < ShakyTiltDeg) Enter("release", "Release");
                }
                else c.SteadyAt = -1;
                break;
            case "release":
                _orders.Remove("charge");
                _orders.Add("release");
                if (!c.Clamped) { _orders.Remove("release"); _orders.Add("deck-open"); Enter("released", "Release"); }
                break;
            case "released":
                _orders.Add("deck-open");
                if (feet == 0 && (want == "off" || Now - c.Since > 8)) { EndWork(GivenWh(c) > 0.5 ? "Completed" : "Failed", GivenWh(c) > 0.5 ? "CHARGED" : "NOTHING_GIVEN", Result()); return false; }
                if (feet > 0 && Now - c.Since > 60) { _orders.Add("clamp"); Enter("contact", "OnDeck", "GUEST_STAYS"); }
                break;
        }
        // Nobody stands there and nobody wants to come: the word of the aircraft ends it.
        if (want == "off" && feet == 0 && c.State is "coming" or "open" or "wait" or "clear" && c.Word is not null) { EndWork(GivenWh(c) > 0.5 ? "Completed" : "Failed", GivenWh(c) > 0.5 ? "CHARGED" : "GUEST_WENT_" + c.Word.State, Result()); return false; }
        Beacon(c);
        return false;
    }

    private void Beacon(Carrying c)
    {
        double every = c.State is "wait" or "clear" or "contact" or "release" or "released" || c.State == "open" && c.Word is { UpM: > 0 and < 40 } ? 0.4 : c.State is "clamped" or "charging" ? 1 : 2;
        if (Now - c.SentAt < every - 1e-6) return;
        c.SentAt = Now;
        Vec3 p = _body.Position, v = _body.Velocity;
        Send(c.Aircraft, new DeckBeacon(_config.VehicleId, Math.Round(Now, 2), Math.Round(p.X, 2), Math.Round(p.Y, 2), Math.Round(p.Z + _config.Deck!.HeightM, 2), Math.Round(v.X, 2), Math.Round(v.Y, 2), Math.Round(_body.YawDeg, 1),
            Math.Round(TurnRateDegS(), 1), Math.Round(_body.RollDeg, 1), Math.Round(_body.PitchDeg, 1), Math.Round(_body.PositionStdM, 2), c.State == "clear")
            { CallId = c.CallId, State = c.State, Reason = c.Reason, GivenWh = Math.Round(GivenWh(c), 1), MayGiveWh = Math.Round(Math.Max(0, c.MayGiveWh - GivenWh(c)), 1) }, MessagePriority.High);
    }

    /// <summary>The work of the boat ended. Somebody who still stands on the deck stays in the clamps and rides along.</summary>
    private void CloseCarrying(string outcome)
    {
        if (_carrying is null) return;
        if (outcome == "Failed" && _carrying.Reason is "TURNS" or "ROLLS" or "TOO_FAST") _carryFailedAt = Now;
        _carrying = null;
        _promised = null;
    }
}
