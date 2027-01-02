using Hydronom.Core.Domain;

namespace Hydronom.Simulation.Fleet;

/// <summary>Contacts on a landing pad on land that charge the battery of an aircraft standing on them.</summary>
public sealed record FleetCharger(string Id, double X, double Y, double RadiusM, double PowerW, double Efficiency);

/// <summary>A deck on a boat on which an aircraft can stand, be held and be charged. All values are assumptions of the design, not measurements.</summary>
/// <param name="HeightM">Of the deck over the water line of the boat.</param>
/// <param name="ClampHoldN">What the closed clamps hold at each foot.</param>
public sealed record FleetDeckSpec(double LengthM, double WidthM, double HeightM, double Friction, double ClampHoldN, double ClampS, double PowerW, double Efficiency)
{
    public double MaxLoadKg { get; init; } = 15;
}

/// <summary>Energy that left one store, what arrived in the other and what became heat. The three always add up.</summary>
public readonly record struct EnergyTransfer(double FromWh, double ToWh, double HeatWh)
{
    /// <summary>
    /// What a charger gives in one step. A lithium battery takes the full power up to nine tenths and less and less after that. Nothing goes into a full
    /// battery, and nothing comes out of an empty one.
    /// </summary>
    public static EnergyTransfer Step(double powerW, double efficiency, double sourceWh, double storedWh, double capacityWh, double dt)
    {
        if (!(powerW > 0) || !(efficiency is > 0 and <= 1) || !(capacityWh > 0) || !(dt > 0)) return default;
        double full = storedWh / capacityWh, taper = full < 0.9 ? 1 : Math.Clamp((1 - full) / 0.1, 0.05, 1);
        double to = Math.Min(powerW * efficiency * taper * dt / 3600, Math.Min(Math.Max(0, capacityWh - storedWh), Math.Max(0, sourceWh) * efficiency));
        return to <= 0 ? default : new(to / efficiency, to, to / efficiency - to);
    }
}

/// <summary>True pose and motion of a body, as its own physics gave it.</summary>
public readonly record struct BodyPose(Vec3 Position, Vec3 Velocity, Orientation Attitude);

/// <summary>What happened on a deck, for the record and the referee.</summary>
/// <param name="Kind">Contact, Lost, Clamped, Released, ChargeBegin, ChargeEnd or Left.</param>
/// <param name="EdgeM">Way from the outermost foot to the nearest edge of the deck. Negative beyond it.</param>
public sealed record DeckEvent(double AtS, string Boat, string Aircraft, string Kind, double OffM, double EdgeM, double DownMps, double SideMps, double TiltDeg, double HeadingDeg, string Note);

/// <summary>
/// One deck and the aircraft that may stand on it. The deck moves as the boat under it does. The contact of the feet is part of the physics of the aircraft,
/// what they press comes back on the boat, clamps close only on feet that rest, and energy flows only through closed clamps while both sides order it.
/// Nothing here puts a vehicle anywhere.
/// </summary>
public sealed class DeckDock(string boat, string aircraft, FleetDeckSpec spec, double footHalfBaseM, double footHalfTrackM, Vec3 boatMassCentreM)
{
    private Orientation? _before;
    private double _clampSince = -1, _releaseSince = -1, _feetSince = -1;
    private int _feet;
    private bool _charges, _near;
    private double _down, _side;

    public string Boat { get; } = boat;
    public string Aircraft { get; } = aircraft;
    public FleetDeckSpec Spec { get; } = spec;
    public MovingDeck Deck { get; private set; }
    public bool Clamped { get; private set; }
    public bool Stands => _feet > 0 || Clamped;
    public bool Charges => _charges;
    public bool Open { get; private set; }
    public double FromWh { get; private set; }
    public double ToWh { get; private set; }
    public double HeatWh { get; private set; }
    public List<DeckEvent> Events { get; } = [];
    private int _told;
    /// <summary>What happened since the last time that somebody asked.</summary>
    public DeckEvent[] New() { var all = Events.Skip(_told).ToArray(); _told = Events.Count; return all; }

    /// <summary>Moves the deck with the boat. The turning rate comes from two attitudes that follow each other.</summary>
    public void Move(BodyPose carrier, double dt)
    {
        var q = carrier.Attitude;
        var omega = Vec3.Zero;
        if (_before is { } p)
            foreach (var axis in (Vec3[])[new(1, 0, 0), new(0, 1, 0), new(0, 0, 1)])
            {
                Vec3 a = p.BodyToWorld(axis), b = q.BodyToWorld(axis);
                omega += Vec3.Cross(a, b) * (0.5 / dt);
            }
        _before = q;
        var arm = q.BodyToWorld(new Vec3(0, 0, Spec.HeightM));
        Deck = new(carrier.Position + arm, q, carrier.Velocity + Vec3.Cross(omega, arm), omega, Spec.LengthM / 2, Spec.WidthM / 2, Spec.Friction, Clamped ? Spec.ClampHoldN : 0);
    }

    /// <summary>The deck matters to the physics of an aircraft that is close to it.</summary>
    public bool Near(BodyPose guest) => _near = Flat(guest.Position - Deck.CenterM) < 6 && guest.Position.Z - Deck.CenterM.Z is > -3 and < 6;

    /// <summary>Clamps and current after a step, and what the step moved from one battery to the other.</summary>
    /// <param name="feet">Feet that touch the deck.</param>
    public EnergyTransfer Work(double t, double dt, BodyPose guest, int feet, string[] boatOrders, string[] guestOrders, double boatWh, double guestWh, double guestCapacityWh)
    {
        Open = boatOrders.Contains("deck-open");
        var over = guest.Velocity - Deck.VelocityWorldMps;
        var up = Deck.Orientation.BodyToWorld(new Vec3(0, 0, 1));
        double down = -Vec3.Dot(over, up), side = (over + up * down).Length;
        if (feet > 0 && _feet == 0) { _feetSince = t; Note(t, "Contact", guest, $"{feet} feet", Math.Max(down, _down), Math.Max(side, _side)); }
        if (feet == 0 && _feet > 0) Note(t, Clamped ? "Lost" : "Left", guest, Clamped ? "torn from the clamps" : "", down, side);
        if (feet == 0 && Clamped) (Clamped, _clampSince) = (false, -1);
        (_feet, _down, _side) = (feet, down, side);

        bool release = boatOrders.Contains("release") || guestOrders.Contains("release");
        if (Clamped && release)
        {
            if (_releaseSince < 0) _releaseSince = t;
            if (t - _releaseSince >= Spec.ClampS) { (Clamped, _releaseSince) = (false, -1); Note(t, "Released", guest, guestOrders.Contains("release") ? "by the aircraft" : "by the boat", down, side); }
        }
        else _releaseSince = -1;
        // The clamps do not catch anybody: they close on four feet that rest.
        if (!Clamped && !release && boatOrders.Contains("clamp") && feet >= 4 && over.Length < 0.25)
        {
            if (_clampSince < 0) _clampSince = t;
            if (t - _clampSince >= Spec.ClampS) { (Clamped, _clampSince) = (true, -1); Note(t, "Clamped", guest, "", down, side); }
        }
        else _clampSince = -1;

        bool flows = Clamped && feet >= 3 && boatOrders.Contains("charge") && guestOrders.Contains("charge");
        var moved = flows ? EnergyTransfer.Step(Spec.PowerW, Spec.Efficiency, boatWh, guestWh, guestCapacityWh, dt) : default;
        if (moved.ToWh > 0 != _charges)
        {
            _charges = moved.ToWh > 0;
            Note(t, _charges ? "ChargeBegin" : "ChargeEnd", guest, _charges ? "" : $"{ToWh:F1} Wh over all, {(flows ? "battery full" : !Clamped ? "clamps open" : boatOrders.Contains("charge") ? "the aircraft has enough" : "the boat gives no more")}", down, side);
        }
        (FromWh, ToWh, HeatWh) = (FromWh + moved.FromWh, ToWh + moved.ToWh, HeatWh + moved.HeatWh);
        return moved;
    }

    /// <summary>What the feet press on the deck, as force in the world and as moment about the mass of the boat in its own frame.</summary>
    public (Vec3 ForceWorldN, Vec3 TorqueBodyNm) OnBoat(BodyPose carrier, Vec3 forceWorldN, Vec3 torqueAboutDeckWorldNm)
    {
        var arm = carrier.Attitude.BodyToWorld(new Vec3(0, 0, Spec.HeightM) - boatMassCentreM);
        return (forceWorldN, carrier.Attitude.WorldToBody(torqueAboutDeckWorldNm + Vec3.Cross(arm, forceWorldN)));
    }

    public double EdgeM(BodyPose guest)
    {
        double least = double.PositiveInfinity;
        for (int f = 0; f < 4; f++)
        {
            var foot = guest.Position + guest.Attitude.BodyToWorld(new Vec3(f < 2 ? footHalfBaseM : -footHalfBaseM, f % 2 == 0 ? footHalfTrackM : -footHalfTrackM, 0));
            var local = Deck.Orientation.WorldToBody(foot - Deck.CenterM);
            least = Math.Min(least, Math.Min(Deck.HalfLengthM - Math.Abs(local.X), Deck.HalfWidthM - Math.Abs(local.Y)));
        }
        return least;
    }

    private void Note(double t, string kind, BodyPose guest, string note, double down, double side)
    {
        double tilt = Math.Acos(Math.Clamp(Deck.Orientation.BodyToWorld(new Vec3(0, 0, 1)).Z, -1, 1)) * 180 / Math.PI, turn = guest.Attitude.YawDeg - Deck.Orientation.YawDeg;
        Events.Add(new(Math.Round(t, 2), Boat, Aircraft, kind, Math.Round(Flat(Deck.Orientation.WorldToBody(guest.Position - Deck.CenterM)), 2), Math.Round(EdgeM(guest), 2), Math.Round(down, 2), Math.Round(side, 2),
            Math.Round(tilt, 1), Math.Round(turn - 360 * Math.Round(turn / 360), 1), note));
    }

    private static double Flat(Vec3 v) => Math.Sqrt(v.X * v.X + v.Y * v.Y);
}
