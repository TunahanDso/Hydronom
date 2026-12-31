using Hydronom.Core.Domain;

namespace Hydronom.Core.Fleet.Operation;

/// <summary>Every step of an aircraft that takes energy from a boat, and every way in which that can end.</summary>
public enum DockState
{
    SupportRequested, FeasibilityEvaluation, RendezvousProposed, RendezvousAccepted, Approaching, RelativeLocalization, DeckTracking, LandingAuthorized, Descending, ContactDetected,
    Secured, Charging, ChargeCompleted, ReleaseAuthorized, TakingOff, MissionResumed,
    Rejected, Aborted, PositionLost, DeckUnstable, EnergyInsufficient, CommunicationLost, ContactFailed, ChargingInterrupted, EmergencyRecovery
}

/// <param name="Figures">What was measured at that moment, such as the distance from the middle of the deck.</param>
public sealed record DockStep(double AtS, DockState State, string Reason, Dictionary<string, double>? Figures);

/// <summary>
/// Where such a support stands. It knows which step may follow which, so nobody charges who does not stand in closed clamps, and nobody comes down without the
/// word of the boat.
/// </summary>
public sealed class DockProcess(string callId, string boat, string aircraft)
{
    private static readonly DockState[] Ends = [DockState.Rejected, DockState.MissionResumed, DockState.EmergencyRecovery];
    private static readonly DockState[] InTheAir = [DockState.Aborted, DockState.PositionLost, DockState.DeckUnstable, DockState.EnergyInsufficient, DockState.CommunicationLost];

    private static readonly Dictionary<DockState, DockState[]> Next = new()
    {
        [DockState.SupportRequested] = [DockState.FeasibilityEvaluation, DockState.Rejected, DockState.CommunicationLost, DockState.Aborted],
        [DockState.FeasibilityEvaluation] = [DockState.RendezvousProposed, DockState.Rejected, DockState.EnergyInsufficient, DockState.CommunicationLost, DockState.Aborted],
        [DockState.RendezvousProposed] = [DockState.RendezvousAccepted, DockState.Rejected, DockState.EnergyInsufficient, DockState.CommunicationLost, DockState.Aborted],
        [DockState.RendezvousAccepted] = [DockState.Approaching, .. InTheAir],
        [DockState.Approaching] = [DockState.RelativeLocalization, .. InTheAir],
        [DockState.RelativeLocalization] = [DockState.DeckTracking, .. InTheAir],
        [DockState.DeckTracking] = [DockState.LandingAuthorized, DockState.RelativeLocalization, .. InTheAir],
        [DockState.LandingAuthorized] = [DockState.Descending, .. InTheAir],
        [DockState.Descending] = [DockState.ContactDetected, DockState.ContactFailed, .. InTheAir],
        [DockState.ContactDetected] = [DockState.Secured, DockState.ContactFailed, DockState.Aborted, DockState.DeckUnstable, DockState.CommunicationLost],
        [DockState.Secured] = [DockState.Charging, DockState.ReleaseAuthorized, DockState.ChargingInterrupted, DockState.ContactFailed, DockState.EmergencyRecovery],
        [DockState.Charging] = [DockState.ChargeCompleted, DockState.ChargingInterrupted, DockState.EmergencyRecovery],
        [DockState.ChargingInterrupted] = [DockState.Charging, DockState.ReleaseAuthorized, DockState.EmergencyRecovery],
        [DockState.ChargeCompleted] = [DockState.ReleaseAuthorized, DockState.EmergencyRecovery],
        [DockState.ReleaseAuthorized] = [DockState.TakingOff, DockState.EmergencyRecovery],
        [DockState.TakingOff] = [DockState.MissionResumed, DockState.EmergencyRecovery],
        // An attempt that failed goes up and may begin again, or ends with another plan.
        [DockState.Aborted] = [DockState.RelativeLocalization, DockState.Approaching, DockState.EmergencyRecovery, DockState.MissionResumed],
        [DockState.PositionLost] = [DockState.RelativeLocalization, DockState.Approaching, DockState.EmergencyRecovery, DockState.MissionResumed],
        [DockState.DeckUnstable] = [DockState.RelativeLocalization, DockState.Approaching, DockState.EmergencyRecovery, DockState.MissionResumed],
        [DockState.CommunicationLost] = [DockState.RelativeLocalization, DockState.Approaching, DockState.EmergencyRecovery, DockState.MissionResumed],
        [DockState.ContactFailed] = [DockState.RelativeLocalization, DockState.Approaching, DockState.EmergencyRecovery, DockState.MissionResumed, DockState.ContactDetected],
        [DockState.EnergyInsufficient] = [DockState.EmergencyRecovery],
        [DockState.Rejected] = [], [DockState.MissionResumed] = [], [DockState.EmergencyRecovery] = []
    };

    private readonly List<DockStep> _steps = [];
    public string CallId => callId;
    public string Boat => boat;
    public string Aircraft => aircraft;
    public IReadOnlyList<DockStep> Steps => _steps;
    public DockState? State => _steps.Count == 0 ? null : _steps[^1].State;
    public bool Over => State is { } s && Ends.Contains(s);
    /// <summary>First contacts and attempts that were broken off, for the record.</summary>
    public int Attempts => _steps.Count(s => s.State == DockState.Descending);
    public Action<DockStep>? Changed { get; set; }

    public static bool May(DockState? from, DockState to) => from is null ? to == DockState.SupportRequested : Next[from.Value].Contains(to);

    /// <summary>False, and nothing changes, when that step cannot follow the present one.</summary>
    public bool To(double at, DockState state, string reason = "", Dictionary<string, double>? figures = null)
    {
        if (State == state || !May(State, state)) return false;
        var step = new DockStep(at, state, reason, figures);
        _steps.Add(step);
        Changed?.Invoke(step);
        return true;
    }
}

/// <summary>One way to go on when the battery does not reach for the work that is left.</summary>
/// <param name="Kind">base, boat, handover, less or stop.</param>
/// <param name="ReadyInS">Seconds until the vehicle can work again, there and back included.</param>
/// <param name="EnergyWh">What it takes from the own battery until then.</param>
/// <param name="GainWh">What the battery has more afterwards.</param>
public sealed record EnergyOption(string Kind, bool Possible, string Reason, double ReadyInS, double EnergyWh, double GainWh)
{
    /// <summary>The possible one that is ready first. Nobody lands on a moving boat when the base is nearer.</summary>
    public static EnergyOption? Best(IEnumerable<EnergyOption> all) => all.Where(o => o.Possible).OrderBy(o => o.ReadyInS).ThenBy(o => o.Kind, StringComparer.Ordinal).FirstOrDefault();
}

/// <summary>
/// Place and motion of a deck relative to an aircraft that looks at its marker. The own place falls out of it: satellites may be two meters off, and the camera
/// still brings the vehicle over the middle. The word of the boat about its own place is only the start of the search.
/// </summary>
public sealed class DeckTrack
{
    /// <summary>A boat on the water changes its speed by about this much within a second.</summary>
    private const double SwayMps2 = 0.25, SwayM2PerS3 = SwayMps2 * SwayMps2;
    private readonly Queue<double> _looks = new();
    private double _pxx, _pxv, _pvv;
    private Vec3 _p, _v;
    private double _at = double.NaN, _yaw, _yawRate, _z;

    /// <summary>Looks within the last two seconds.</summary>
    public int Looks(double now) { while (_looks.Count > 0 && now - _looks.Peek() > 2) _looks.Dequeue(); return _looks.Count; }
    public double LastLookS { get; private set; } = double.NegativeInfinity;
    public bool Known => !double.IsNaN(_at);
    public Vec3 At(double t) => _p + _v * (t - _at) + new Vec3(0, 0, _z - _p.Z);
    public Vec3 VelocityMps => _v;
    public double YawAt(double t) => _yaw + _yawRate * Math.Clamp(t - _at, 0, 3);
    public double StdAt(double t) { double dt = Math.Max(0, t - _at); return Math.Sqrt(_pxx + 2 * dt * _pxv + dt * dt * _pvv + SwayM2PerS3 * dt * dt * dt / 3); }

    public void Forget() { (_at, LastLookS) = (double.NaN, double.NegativeInfinity); _looks.Clear(); }

    /// <param name="frame">Error that the own place has now. The own place carries it, and the deck seen from there carries the same.</param>
    /// <param name="deck">Middle of the deck, in the frame of the own estimate.</param>
    public void Look(double t, Vec3 deck, double yawDeg, double std)
    {
        _looks.Enqueue(t);
        LastLookS = t;
        Update(t, deck, null, yawDeg, std, 0);
    }

    /// <summary>What the boat says about itself. Two receivers, two errors: it counts little beside a look, and nothing right after one.</summary>
    public void Hear(double t, Vec3 deck, Vec3 velocity, double yawDeg, double yawRate, double std)
    {
        _yawRate = yawRate;
        if (t - LastLookS < 2) return;
        Update(t, deck, velocity, yawDeg, Math.Max(1, std), 0.15);
    }

    private void Update(double t, Vec3 deck, Vec3? velocity, double yawDeg, double std, double speedStd)
    {
        double r = std * std;
        if (!Known || t - _at > 20 || Flat(At(t) - deck) > 6 + 4 * (StdAt(t) + std))
        {
            (_p, _v, _at, _yaw, _z) = (deck, velocity ?? Vec3.Zero, t, yawDeg, deck.Z);
            (_pxx, _pxv, _pvv) = (r, 0, velocity is null ? 0.5 : speedStd * speedStd);
            return;
        }
        double dt = Math.Max(0, t - _at);
        var p = _p + _v * dt;
        double pxx = _pxx + 2 * dt * _pxv + dt * dt * _pvv + SwayM2PerS3 * dt * dt * dt / 3, pxv = _pxv + dt * _pvv + SwayM2PerS3 * dt * dt / 2, pvv = _pvv + SwayM2PerS3 * dt;
        double k = pxx / (pxx + r), g = pxv / (pxx + r);
        var off = new Vec3(deck.X - p.X, deck.Y - p.Y, 0);
        (_p, _v) = (p + off * k, _v + off * g);
        (_pxx, _pxv, _pvv) = ((1 - k) * pxx, (1 - k) * pxv, pvv - g * pxv);
        if (velocity is { } said)
        {
            double kv = _pvv / (_pvv + speedStd * speedStd);
            _v += (new Vec3(said.X, said.Y, 0) - _v) * kv;
            _pvv *= 1 - kv;
        }
        _z += (deck.Z - _z) * (velocity is null ? 0.3 : 0.1);
        double turn = yawDeg - _yaw;
        _yaw += (velocity is null ? 0.3 : 0.5) * (turn - 360 * Math.Round(turn / 360));
        _at = t;
    }

    private static double Flat(Vec3 v) => Math.Sqrt(v.X * v.X + v.Y * v.Y);
}
