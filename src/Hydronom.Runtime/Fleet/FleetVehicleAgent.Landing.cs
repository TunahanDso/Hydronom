using System.Globalization;
using Hydronom.Core.Domain;

namespace Hydronom.Runtime.Fleet;

public sealed partial class FleetVehicleAgent
{
    // ---- Coming down on a small place ----

    /// <summary>Height at which the vehicle comes to rest over the place before it goes down, and where a landing that does not fit goes back to.</summary>
    private const double GateHeightM = 4.0;
    /// <summary>Off the place and speed over ground with which it may leave the gate. The gear takes a sideways speed badly, and there is no thrust backwards.</summary>
    private const double GateOffM = 1.0, GateSpeedMps = 0.45, GateHoldS = 1.5;
    /// <summary>Limits on the last metres. Beyond them it goes up again as long as it is high enough for that and has the energy.</summary>
    private const double LandOffM = 2.0, LandSpeedMps = 0.9, CommitHeightM = 0.9;
    /// <summary>A target below the ground keeps the descent going until the gear stands, instead of creeping down the last half metre.</summary>
    private const double PressDownM = -0.4;
    /// <summary>Height of the last look before the ground. It also keeps the vehicle from falling through the whole way at once.</summary>
    private const double FlareHeightM = 1.2;
    private const int MaxGoArounds = 4;
    /// <summary>So long it waits over the place for a good moment, and in so many seconds more it opens the gate up to nearly the limits of the last metres.</summary>
    private const double GatePatienceS = 8, GateOpensS = 10, WideGate = 1.8;
    /// <summary>Seconds from the gate until the gear carries the vehicle.</summary>
    private const double FromGateToGroundS = 14;

    private int _goArounds;
    private double _gateSince = -1, _overPlaceSince = -1;
    private bool _pausesDescent;
    private Vec3 _landAt;
    public int GoArounds { get; private set; }

    /// <summary>An attempt more costs about this much. It may use what the flight still has, never the reserve.</summary>
    private double GoAroundWh => 60 * Math.Max(Energy.MeasuredMovingW, NominalPowerW()) / 3600;
    private bool MayGoAround => _goArounds < MaxGoArounds && _body.RemainingWh - GoAroundWh > ReserveWh;

    private void PlanLanding(Vec3 pad)
    {
        (_goArounds, _landAt) = (0, pad);
        _steps.Add(PadClear("LandingClear"));
        _steps.Add(new("LandApproach", BeginApproach, AtTheGate, 240));
        _steps.Add(new("Land", () => { (_legSpeed, _touchesDown) = (null, false); _body.Descend("FleetLand", _landAt with { Z = Floor + FlareHeightM }); }, OnTheGround, 60));
        _steps.Add(new("SettleLanding", _body.Clear, StandsAtPlace, 20, false));
        _steps.Add(new("Landed", () => EndWork("Completed", "LANDED"), () => true));
    }

    private void BeginApproach()
    {
        (_legSpeed, _gateSince, _overPlaceSince, _pausesDescent) = (null, -1, -1, false);
        // From the ground it goes straight up first: moving sideways there would drag the gear.
        var p = _body.Position;
        _body.Descend("FleetLandApproach", Up < 1.5 ? new(p.X, p.Y, Floor + GateHeightM) : _landAt with { Z = Floor + GateHeightM });
        _climbsFirst = Up < 1.5;
    }

    private bool _climbsFirst, _touchesDown;

    /// <summary>
    /// Down a cone that ends over the place. Whoever leaves the cone stays at its height until it is back inside, so it never has to correct near the ground.
    /// Without a position it does not go lower: the place would only be a memory.
    /// </summary>
    private bool AtTheGate()
    {
        var p = _body.Position;
        double off = Flat(p - _landAt), speed = Flat(_body.Velocity);
        if (_climbsFirst)
        {
            if (Up < GateHeightM - 1) return false;
            _climbsFirst = false;
            _body.Descend("FleetLandApproach", _landAt with { Z = Floor + GateHeightM });
        }
        bool outside = !_body.KnowsPlace || off > 1.5 + 0.12 * Up + (_pausesDescent ? 0 : 1);
        if (outside != _pausesDescent && (Up > GateHeightM + 1.5 || !outside))
        {
            _pausesDescent = outside;
            _body.Descend("FleetLandApproach", _landAt with { Z = outside ? p.Z : Floor + GateHeightM });
        }
        // In a gust, or with a position that wanders, the good moment may never come, and every minute over the place takes energy that is meant for the reserve. So the
        // gate opens with the time, and at once when the way down is all that the battery still has above the reserve.
        if (Math.Abs(Up - GateHeightM) > 0.8) _overPlaceSince = -1; else if (_overPlaceSince < 0) _overPlaceSince = Now;
        double waited = _overPlaceSince < 0 ? 0 : Now - _overPlaceSince, down = FromGateToGroundS * Math.Max(Energy.MeasuredMovingW, NominalPowerW()) / 3600;
        double ease = _body.RemainingWh - down < ReserveWh ? WideGate : 1 + (WideGate - 1) * Math.Clamp((waited - GatePatienceS) / GateOpensS, 0, 1);
        if (!_body.KnowsPlace || Math.Abs(Up - GateHeightM) > 0.8 || off > GateOffM * ease || speed > GateSpeedMps * ease) { _gateSince = -1; return false; }
        if (_gateSince < 0) _gateSince = Now;
        return Now - _gateSince >= GateHoldS;
    }

    private bool OnTheGround()
    {
        var p = _body.Position;
        if ((_relief is null ? p.Z < 0.12 : _body.GearLoaded) && Math.Abs(ClimbOverASecond()) < 0.15) return true;
        if (Up < CommitHeightM) return false; // Too low to go up again without touching: straight down is the smaller risk.
        double off = Flat(p - _landAt), speed = Flat(_body.Velocity);
        if ((_body.KnowsPlace && off <= LandOffM && speed <= LandSpeedMps) || !MayGoAround)
        {
            if (!_touchesDown && Up < FlareHeightM + 0.4)
            {
                _touchesDown = true;
                _body.Descend("FleetLand", _landAt with { Z = Floor + PressDownM });
            }
            return false;
        }
        GoAround(_body.KnowsPlace ? string.Create(CultureInfo.InvariantCulture, $"{off:F1} m off, {speed:F1} m/s over ground") : "no position");
        return false;
    }

    private double _loadedSince = -1;

    /// <summary>
    /// The level of the river, from which every height counts here, rises and falls while a vehicle stands on land. Rotors that keep a height then lift it off its
    /// feet a little and go on burning energy. With the feet light it presses down again, and lets go of everything when they carry it.
    /// </summary>
    private void StayDown()
    {
        if (!_ability.PoweredLift || !(_work is null || Activity == "SettleLanding") || Up > 1.5 || _docking is not null) { _loadedSince = -1; return; }
        if (!_body.GearLoaded)
        {
            _loadedSince = -1;
            if (_body.LegName != "FleetStayDown" || !_body.HasLeg) _body.Descend("FleetStayDown", _body.Position with { Z = Floor + PressDownM });
            return;
        }
        if (_loadedSince < 0) _loadedSince = Now;
        if (Now - _loadedSince > 0.6 && _body.HasLeg) _body.Clear();
    }

    private bool StandsAtPlace()
    {
        if (Rests("Landing", _landAt, 3.5)) return true;
        // It stands, but beside the place. Saying "landed" would be wrong, and staying there helps nobody.
        if (_body.KnowsPlace && Now - _stepStart > 6 && Up < 0.35 && Flat(_body.Velocity) < 0.2 && Flat(_body.Position - _landAt) > 3.5 && MayGoAround)
            GoAround(string.Create(CultureInfo.InvariantCulture, $"stands {Flat(_body.Position - _landAt):F1} m beside the place"));
        return false;
    }

    private void GoAround(string why)
    {
        _goArounds++;
        GoArounds++;
        Note($"goes around: {why}");
        _stepDone = _steps.FindIndex(s => s.Name == "LandApproach");
        (_stepBegun, _rests) = (false, null);
    }
}
