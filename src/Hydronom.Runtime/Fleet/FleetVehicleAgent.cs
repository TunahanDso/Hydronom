using System.Globalization;
using Hydronom.Contracts;
using Hydronom.Core.Communication;
using Hydronom.Core.Domain;
using Hydronom.Core.Fleet;
using Hydronom.Core.Fleet.Operation;
using Hydronom.Core.Fusion.Estimation;

namespace Hydronom.Runtime.Fleet;

/// <summary>What the fleet agent may ask of its vehicle. Everything it reads is the vehicle's own estimate.</summary>
public interface IFleetVehicleBody
{
    double NowS { get; }
    DateTime NowUtc { get; }
    bool HasEstimate { get; }
    /// <summary>False while nothing measures the place and the estimate only carries the last one on. Height and heading may still be good.</summary>
    bool KnowsPlace => HasEstimate;
    Vec3 Position { get; }
    Vec3 Velocity { get; }
    double YawDeg { get; }
    double PositionStdM { get; }
    /// <summary>Height over the bottom from the vehicle's own echo sounder. Null without a fresh measurement.</summary>
    double? HeightOverGroundM { get; }
    double RemainingWh { get; }
    /// <summary>What the loads of the vehicle have drawn, as their meters show it. Energy that a faulty battery loses is missing in <see cref="RemainingWh"/> and does not stand here.</summary>
    double DrawnWh { get; }
    double InitialWh { get; }
    int CompletedLegs { get; }
    /// <summary>False while the drives that work cannot turn the vehicle without pushing it along. The control then keeps it clear by itself.</summary>
    bool CanSteer => true;
    /// <summary>True while the control drives the vehicle back to the place that it holds. It moves then, or is about to.</summary>
    bool Repositions => false;
    bool HasLeg { get; }
    /// <summary>Name of the order that the task manager works on. Null without one.</summary>
    string? LegName { get; }
    /// <summary>Limit from the forecast, on top of the speed that the task asks for. Null for none.</summary>
    double? SpeedLimitMps { set; }
    /// <summary>Water below the keel at a place, as the vehicle knows it from its chart and its echo sounders. A way around an obstacle must not end on a bank.</summary>
    Func<double, double, double>? WaterBelowM { set { } }
    IReadOnlyList<Vec3> RemainingRoute { get; }
    void Go(string name, IReadOnlyList<Vec3> route, double toleranceM, double? maxSpeedMps, bool loop);
    /// <summary>Leaves a dangerous place without slowing down because of the danger.</summary>
    void Escape(Vec3 to, double speedMps);
    /// <summary>Drives a way with the stern ahead. Who cannot do that drives it forwards.</summary>
    void Back(string name, IReadOnlyList<Vec3> route, double speedMps) => Go(name, route, 1.2, speedMps, false);
    void Vertical(string name, double z);
    /// <summary>Up or down to a height over a given place, and not over the one where it happens to be.</summary>
    void Descend(string name, Vec3 to) => Vertical(name, to.Z);
    void Hold(string name, Vec3 at);
    void Clear();
    void SetObstacle(string id, string kind, double x, double y, double radiusM, bool active);
    void SeeObstacle(string id, Vec3 position, double radiusM, double uncertaintyM, Vec3 velocity, double lifeS, bool own);
    /// <summary>A fresh look or a fresh report says that the obstacle is no longer where it was told.</summary>
    void FreeObstacle(string id);
    PositionFixResult Fix(ExternalPositionFix fix);
    /// <summary>The switches at the feet of the gear are pressed.</summary>
    bool GearLoaded => false;
    /// <summary>Height of the ground below by the chart, or of the place that it lands on.</summary>
    double GroundZ { set { } }
    /// <summary>Stays over a place that moves, exactly enough for a deck. Called again and again with what is known of it now.</summary>
    void Follow(string name, Vec3 to, Vec3 velocity, double yawDeg) => Descend(name, to);
    double RollDeg => 0;
    double PitchDeg => 0;
    /// <summary>Power that a charging contact puts into the battery now, or takes out of it (negative).</summary>
    double ChargingW => 0;
    /// <summary>All that came over charging contacts, less what went out over them.</summary>
    double ChargedWh => 0;
    /// <summary>Contact switches of the own deck: feet that stand on it, and whether the clamps are closed.</summary>
    int FeetOnDeck => 0;
    bool DeckClamped => false;
    /// <summary>Motion of the water or the air around the vehicle, from its own push and its speed over ground.</summary>
    Vec3 DriftMps => Vec3.Zero;
}

/// <summary>What the vehicle is able to do, taken from its profile.</summary>
/// <param name="Domains">Any of "air", "surface_water", "underwater", "ground".</param>
public sealed record FleetVehicleAbility(string VehicleId, string DisplayName, string ProfileId, string Platform, string[] Domains, string[] Capabilities, double RadiusM, double HalfHeightM,
    double CruiseMps, double VerticalMps, double MaxDepthM, double MaxOperatingS, double ReserveShare, bool PoweredLift, bool ControlsHeight, string[] Links)
{
    public double MassKg { get; init; }
    /// <summary>Longest side of the rectangle of the feet or wheels.</summary>
    public double GearM { get; init; }
}

/// <summary>
/// The part of each Runtime that makes it a member of a fleet. It reports the vehicle, judges orders by the vehicle's own limits, turns an accepted task into
/// legs for the task manager, keeps local and shared knowledge apart, and acts on its own when the link or the energy is gone. The behaviour follows from
/// the ability of the vehicle, never from its name.
/// </summary>
public sealed partial class FleetVehicleAgent
{
    public const double SurfaceAntennaZ = -0.3, TransitDepthZ = -5;
    private readonly IFleetVehicleBody _body;
    private readonly FleetVehicleAbility _ability;
    private readonly FleetNodeConfigV1 _config;
    private readonly VehicleFleetAgent _identity;
    private readonly ObservationStore _knowledge;
    private readonly HashSet<string> _seenMessages = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FleetCommandResult> _answered = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (VehicleTrack Track, double HeardS, string Link, bool Direct)> _peers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (double At, string Link)> _heard = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _sentAt = new(StringComparer.Ordinal);
    private readonly List<(double At, Vec3 Position, double Yaw)> _trail = [];
    private readonly List<Echo> _echoes = [];
    private readonly List<FleetOutboxV1> _outbox = [];
    private readonly List<string> _log = [];
    private readonly List<Step> _steps = [];
    private Work? _work;
    private bool _stepBegun;
    private Vec3? _post;
    private readonly List<Look> _looks = [];
    private int _blocks;
    private double _radioHeard = -1000;
    private double _stepStart, _stepDone;
    private int _legsBefore;
    private long _messageNumber;
    private int _echoNumber;
    private bool _recalled, _surfacing;
    private double _lastEnergy = double.NaN, _lastEnergyAt, _started = -1, _blockedSince = -1;

    /// <summary>A thing that never moved while it was watched stays where it is, also when the sensor that saw it fails.</summary>
    private const double RememberS = 1800, SeenLongS = 5;
    private const int SeenOften = 10;

    private sealed class Echo { public double StdM; public string Id = ""; public Vec3 P, V; public double R, Last, First; public int Hits; public string? Explained; public string Sensor = ""; }
    /// <param name="NeedsLeg">False for a step that waits for a condition without an order to the task manager.</param>
    private sealed record Step(string Name, Action Begin, Func<bool> Done, double TimeoutS = 900, bool NeedsLeg = true);
    private sealed class Work
    {
        public string Id = "", Kind = "";
        public long Revision;
        public double AcceptedS, LastReportS;
        public Vec3 Target;
        public string Sensor = "";
        public SurveyedArea? Area;
        /// <summary>The same for a camera near the ground.</summary>
        public PatrolCover? Cover;
        /// <summary>Spread of the place that the order names. The station says it, or a boat with satellites is assumed.</summary>
        public double TargetStdM = 1.5;
        public AbsenceEvidence? Absence;
        /// <summary>Second at which the vehicle reached its place and began the work itself.</summary>
        public double? AtPlaceS { get; set; }
        public double AbsenceTold;
        public int Searches;
        // A support: who asked, how much it matters, until when the vehicle may work on it, and when it expects to be done.
        public string Caller = "";
        public double Urgency, UntilS = double.PositiveInfinity, EndsAtS;
        public SupportCall? Call;
        public bool Answered;
    }

    public FleetVehicleAgent(IFleetVehicleBody body, FleetVehicleAbility ability, FleetNodeConfigV1 config)
    {
        (_body, _ability, _config) = (body, ability, config);
        _knowledge = new(config.VehicleId);
        _independent = config.Settings?.GetValueOrDefault("Fleet:Independent") == "true";
        _advanced = config.Settings?.GetValueOrDefault("Fleet:Advanced") == "true";
        _peerAssistance = !_independent && (config.Settings is null || !config.Settings.TryGetValue("Fleet:PeerAssistance", out var enabled)
            || bool.Parse(enabled));
        _identity = new(new NodeIdentity
        {
            NodeId = config.VehicleId, DisplayName = config.DisplayName, NodeType = "Vehicle", VehicleType = ability.Platform, Role = "Member",
            HardwareProfile = ability.ProfileId, SoftwareVersion = "fleet-node-1", IsSimulation = true
        }, config.GroundId);
        _relief = config.Land is null ? null : config.Settings?.GetValueOrDefault("Fleet:Relief");
        if (_relief is "Support" or "Energy")
            _desk = new(config.VehicleId)
            {
                // Energy from a boat is only one of the ways. The caller compares them with the figures of the offer in hand.
                Declines = (call, offer) =>
                {
                    if (call.Kind != "charge" || _docking is not { } d) return null;
                    d.Options = EnergyOptions(offer, d.TargetWh);
                    var best = EnergyOption.Best(d.Options);
                    return best?.Kind == "boat" ? null : best?.Kind == "base" ? "BASE_IS_READY_SOONER" : "BOAT_" + d.Options.First(o => o.Kind == "boat").Reason;
                }
            };
        _kits = config.Kits;
        Energy = new(NominalPowerW(), 12, Math.Max(0.1, ability.CruiseMps));
    }

    public VehicleEnergyModel Energy { get; }
    public ObservationStore Knowledge => _knowledge;
    public string Activity { get; private set; } = "Ready";
    public string? TaskId => _work?.Id;
    public FleetExecutionV1? Execution => _work is { } w
        ? new(_config.VehicleId, w.Id, w.Revision, Now, double.IsFinite(_executionEnd) ? _executionEnd : null) : null;
    public long TaskRevision => _work?.Revision ?? 0;
    public double Progress { get; private set; }
    /// <summary>True when measured rates and the forecast of the twin may change decisions.</summary>
    public bool TwinActs { get; init; }
    public bool TwinComputes { get; init; }
    /// <summary>True when the rates learned in this run may change decisions, also without a twin.</summary>
    public bool LearnedRatesAct { get; init; }
    private bool RatesAct => TwinActs || LearnedRatesAct;
    public FleetVehicleAbility Ability => _ability;
    public double GroundHeardS => _heard.TryGetValue(_config.GroundId, out var h) ? h.At : -1;
    public IEnumerable<(string Id, double HeardS)> Peers => _peers.Select(p => (p.Key, p.Value.HeardS));
    public VehicleTrack? OwnTrack { get; private set; }
    private double Now => _body.NowS;
    private bool Submerged => !_ability.PoweredLift && _body.Position.Z < SurfaceAntennaZ - 0.1;
    private string[] LinksNow => _ability.Links.Where(l => l == "acoustic" ? _body.Position.Z < 0.25 && !_ability.PoweredLift : !Submerged).OrderBy(l => l == "acoustic").ToArray();

    private double NominalPowerW() => _ability.PoweredLift ? 350 : _ability.ControlsHeight ? 60 : Rolls ? 90 : 160; // Planning value before the vehicle has measured its own.

    public (FleetOutboxV1[] Outbox, string[] Log) Drain()
    {
        var r = (_outbox.ToArray(), _log.ToArray());
        _outbox.Clear();
        _log.Clear();
        return r;
    }

    private void Note(string text) => _log.Add(text);

    // ---- One call per simulation step ----

    public void Update(FleetNodeStepV1 step)
    {
        if (_started < 0) (_started, _lastEnergy, _lastEnergyAt) = (Now, _body.DrawnWh, Now);
        if (_body.KnowsPlace) // A look from an unknown place would put the mark somewhere else.
        {
            _trail.Add((Now, _body.Position, _body.YawDeg));
            if (_trail.Count > 240) _trail.RemoveRange(0, 60);
        }
        if (_advanced && Now >= _executionEnd && _work is not null)
            EndWork("Cancelled", "EXECUTION_WINDOW_ENDED");
        foreach (var m in step.Inbox ?? []) Receive(m);
        // The order is for one kit. A vehicle that waited beside an edge for its place left it standing, and the same person got four.
        if (step.KitsLeft is { } kits)
        {
            if (kits < _kits) _orders.RemoveWhere(o => o.StartsWith("supply:", StringComparison.Ordinal));
            _kits = kits;
        }
        if (step.VisibilityM is { } sight and > 0) _visibilityM = _visibilityM is { } known ? known + 0.1 * (sight - known) : sight;
        if (_advanced && step.Swept is not null && step.SensedAt <= Now)
            foreach (string sensor in step.Swept)
                if (!_sensors.TryGetValue(sensor, out var oldSensor) || oldSensor.LastSweepS is null || oldSensor.LastSweepS < step.SensedAt)
                    _sensors[sensor] = new(sensor, SensorEvidence.Sweep(step.SensedAt, Now), step.SensedAt);
        KeepOdometer(0.05);
        if (step.Swept?.Any(s => s is "lidar" or "sonar") == true) _rangedAt = Math.Max(_rangedAt ?? 0, step.SensedAt);
        if (step.Swept is { Length: > 0 } swept) Sense(step.Returns ?? [], swept, step.SensedAt);
        SteerOverDeck();
        if (Math.Round(Now * 20) % 4 != 0) return; // The rest runs at 5 Hz.
        CloseLooks();
        LearnRates();
        RefreshObstacles();
        Guard();
        if (_work is null && _next is not null) BeginNext();
        if (KeepWater() || WaitToSee() || WaitToKnow() || FreeWheels() || KeepDry() || Evade()) SetPace(1);
        else
        {
            RunSteps();
            // The task authority ends every leg after ten minutes, also one that only keeps the vehicle where it is. Without a new one it would drift away.
            if (_work is null && !_body.HasLeg && _body.KnowsPlace && !(_ability.PoweredLift && (Up < 1.5 || _body.GearLoaded)) && !Rolls && Every("rest-again", 5)) Rest();
            Foresee();
        }
        if (_peerAssistance) { AskForTrack(); AskForHelp(); }
        TickRelief();
        RepeatOrders();
        Talk();
    }

    private void LearnRates()
    {
        double seconds = Now - _lastEnergyAt;
        if (seconds < 1) return;
        // A battery that loses energy makes the store smaller, but the way home no dearer.
        double power = (_body.DrawnWh - _lastEnergy) * 3600 / seconds, speed = Flat(_body.Velocity);
        var way = _body.Velocity * (1 / Math.Max(0.05, speed));
        // A leg that is slow on purpose, such as a look at a mark, says nothing about the way home.
        Energy.Learn(seconds, power, speed, _body.HasLeg && _legSpeed is null && speed > 0.4 * _ability.CruiseMps, way.X, way.Y);
        PowerW = power;
        (_lastEnergy, _lastEnergyAt) = (_body.DrawnWh, Now);
    }

    public double PowerW { get; private set; }

    // ---- Messages ----

    private void Send(string to, object payload, MessagePriority priority, string? onlyLink = null, string? id = null)
    {
        var envelope = FleetWire.Envelope(_config.VehicleId, to, payload, _body.NowUtc, priority, id ?? $"{_config.VehicleId}-{++_messageNumber}");
        Forward(envelope, onlyLink is null ? LinksFor(to) : LinksNow.Contains(onlyLink) ? [onlyLink] : []);
    }

    private void Forward(HydronomEnvelope envelope, IEnumerable<string> links)
    {
        string text = FleetWire.Encode(envelope);
        int bytes = FleetWire.WireBytes(text);
        _seenMessages.Add(envelope.MessageId);
        foreach (string link in links)
            _outbox.Add(new(envelope.MessageId, envelope.TargetNodeId, link, (int)envelope.Priority, bytes, envelope.MessageType, text));
    }

    /// <summary>The way on which the receiver was last heard. An unknown receiver gets the first link that works here.</summary>
    private IEnumerable<string> LinksFor(string to)
    {
        var mine = LinksNow;
        if (mine.Length == 0) return [];
        // Sound is slow and costs much energy. It is not used while the radio works, even when the receiver was last heard under water.
        if (to != "BROADCAST" && _heard.TryGetValue(to, out var h) && mine.Contains(h.Link) && !(h.Link == "acoustic" && to == _config.GroundId && mine[0] != "acoustic" && Now - _radioHeard < 20)) return [h.Link];
        return [mine[0]];
    }

    private bool Relays => _ability.Links.Length > 1 && !Submerged && !_ability.ControlsHeight;

    private void Receive(FleetInboxV1 message)
    {
        HydronomEnvelope? envelope;
        try { envelope = FleetWire.Decode(message.Text); }
        catch (System.Text.Json.JsonException) { Note("message rejected: malformed"); return; }
        if (envelope is null || envelope.SourceNodeId == _config.VehicleId) return;
        if (!_seenMessages.Add(envelope.MessageId)) return; // Doubled by the medium or heard again over a relay.
        // Local, single-hop exchanges cannot refresh ground contact or be relayed.
        if (envelope.Payload is TrackQuery or TrackAnswer or AidRequest or AidAnswer)
        {
            if (!_peerAssistance || message.Link != "acoustic" || envelope.TargetNodeId != _config.VehicleId
                || string.IsNullOrWhiteSpace(envelope.SourceNodeId) || envelope.SourceNodeId == _config.GroundId) return;
            if (envelope.Payload is TrackQuery q) Assist(envelope.SourceNodeId, q);
            else if (envelope.Payload is TrackAnswer reply) ReceiveAnswer(envelope.SourceNodeId, reply);
            else if (envelope.Payload is AidRequest a) Help(envelope.SourceNodeId, a, envelope.MessageId);
            else if (envelope.Payload is AidAnswer said && _aid is { } asked && asked.Peer == envelope.SourceNodeId && asked.Sequence == said.Sequence && !asked.Answered && (!_advanced || Now - asked.At < AidEveryS))
            {
                _aid = asked with { Answered = true };
                Note(said.Reason.Length == 0 ? $"{asked.Peer} comes to help, {said.ArrivesInS:F0} s" : $"{asked.Peer} cannot help: {said.Reason}");
            }
            return;
        }
        // A relayed message arrives over the link of the relay. It says nothing about a direct link to its source.
        _heard[envelope.SourceNodeId] = (Now, message.Link);
        if (message.Link != "acoustic") _radioHeard = Now;
        // In A the surface modem is only a transport for Ground messages.
        if (ReceiveRelief(envelope, message)) { if (Relays) Relay(envelope, message.Link); return; }
        if (Relays && (!_independent || envelope.SourceNodeId == _config.GroundId || envelope.TargetNodeId == _config.GroundId))
            Relay(envelope, message.Link);
        if (envelope.TargetNodeId != _config.VehicleId && !envelope.IsBroadcast) return;
        switch (envelope.Payload)
        {
            case FleetCommand command: Obey(command); break;
            case TaskReceipt done when envelope.SourceNodeId == _config.GroundId: _unconfirmed.RemoveAll(f => f.Report.TaskId == done.TaskId && f.Report.Revision <= done.Revision); break;
            case HazardNotice h when _peerAssistance: Warned(h); break;
            case SharedObservation o when !_independent:
                var (track, reason) = _knowledge.Add(o, Now);
                if (reason == "ADDED" && track!.EvidenceCount == 1) Note($"learned of {track.Id} at ({o.Position.X:F0},{o.Position.Y:F0}) from {o.SourceVehicleId}");
                break;
            // The sonar of a peer sees this vehicle too and cannot always tell who it is. Nobody has to make way for itself.
            case VehicleTrack t when t.VehicleId.Contains("-echo-", StringComparison.Ordinal) && _body.HasEstimate && Flat(t.At(Now) - _body.Position) < 4 + t.PositionStdM + _body.PositionStdM: break;
            case VehicleTrack t when t.VehicleId != _config.VehicleId:
                if (_advanced && t.VehicleId == envelope.SourceNodeId &&
                    t.SensorReport is { Sensors.Length: <= 64 } report && Now - report.PublishedS is >= 0 and < 45 &&
                    report.Sensors.All(s => s is not null && !string.IsNullOrWhiteSpace(s.Kind)) &&
                    (!_peerSensors.TryGetValue(t.VehicleId, out var prior) || prior.PublishedS < report.PublishedS))
                    _peerSensors[t.VehicleId] = report;
                if (!_peers.TryGetValue(t.VehicleId, out var old) || old.Track.AtSeconds < t.AtSeconds) _peers[t.VehicleId] = (t, Now, message.Link, envelope.SourceNodeId == t.VehicleId);
                break;
            case NavigationFix f when !_independent && f.SubjectVehicleId == _config.VehicleId:
                var result = _body.Fix(new(_body.NowUtc.AddSeconds(f.CaptureSeconds - Now), f.X, f.Y, f.StdM, f.MeasuredBy));
                if (_aid is { } pending && pending.Peer == envelope.SourceNodeId && f.MeasuredBy == pending.Peer &&
                    f.CaptureSeconds >= pending.At && Now - pending.At < AidEveryS)
                {
                    RecordAid(_config.VehicleId, pending.Peer, pending.Sequence, result.Accepted ? "FixAccepted" : "FixRejected",
                        result.Reason ?? "", envelope.MessageId, before: result.StdBeforeM, after: result.StdAfterM);
                    Note(FormattableString.Invariant($"aid {pending.Peer} #{pending.Sequence} fix={f.FixId} accepted={result.Accepted} beforeM={result.StdBeforeM:F2} afterM={result.StdAfterM:F2}"));
                }
                Note($"position fix from {f.MeasuredBy}: {(result.Accepted ? "accepted" : result.Reason)} innovation {result.InnovationM:F1} m, std {result.StdBeforeM:F1} to {result.StdAfterM:F1} m");
                break;
        }
    }

    private void Relay(HydronomEnvelope envelope, string arrivedOn)
    {
        if (envelope.TargetNodeId == _config.VehicleId || AnswersFor(envelope, arrivedOn)) return;
        HearAnswer(envelope, arrivedOn);
        foreach (string link in LinksNow.Where(l => l != arrivedOn))
        {
            bool wanted = arrivedOn == "acoustic"
                ? true // What comes out of the water is for the station and the others above it.
                : envelope.TargetNodeId != "BROADCAST" && _heard.TryGetValue(envelope.TargetNodeId, out var h) && h.Link == link;
            if (!wanted) continue;
            Forward(envelope, [link]);
            Hold(envelope, link);
        }
    }

    private bool Every(string what, double seconds)
    {
        if (_sentAt.TryGetValue(what, out double last) && Now - last < seconds - 1e-6) return false;
        _sentAt[what] = Now;
        return true;
    }

    // An acoustic broadcast is normally sent every 8 s. Ask a known surface peer
    // after two missed updates. Only one exchange can be outstanding per diver.
    private (string Peer, long Sequence, double SentS)? _waiting;
    private readonly bool _advanced, _independent;
    private readonly Dictionary<string, SensorEvidence> _sensors = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SensorBulletin> _peerSensors = new(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, SensorBulletin> PeerSensors => _peerSensors;
    public void UpdateSensors(IEnumerable<(string Kind, bool Enabled)> profile, IEnumerable<(string Kind, string State)> runtime)
    {
        if (!_advanced) return;
        foreach (var (kind, enabled) in profile)
            _sensors[kind] = new(kind, enabled ? FleetSensorState.Available : FleetSensorState.Unavailable, null);
        foreach (var (kind, state) in runtime)
            _sensors[kind] = new(kind, SensorEvidence.Parse(state), null);
        foreach (var (kind, sensor) in _sensors.ToArray())
            if (sensor.LastSweepS is not null) _sensors[kind] = sensor with { State = SensorEvidence.Sweep(sensor.LastSweepS, Now) };
    }
    private readonly AssistanceInbox _inbox = new();
    private double _executionEnd = double.PositiveInfinity;
    private (string Peer, long Sequence, double StartWh, double StartS)? _helping;
    private readonly bool _peerAssistance;
    private long _querySequence;
    private double _lastQuery = double.NegativeInfinity;
    private double _lastAnswer = double.NegativeInfinity;
    private const double ReplyWindowS = 8;

    private void AskForTrack()
    {
        if (_waiting is { } pending && (Now - pending.SentS > ReplyWindowS || !Submerged))
        {
            Note($"acoustic expired {pending.Peer} {pending.Sequence}");
            _waiting = null;
        }
        if (!Submerged || !_body.HasEstimate || _emergency is not null || !LinksNow.Contains("acoustic")
            || _waiting.HasValue || Now - _lastQuery < 24) return;
        foreach (var (id, p) in _peers.OrderBy(q => q.Value.Track.AtSeconds).ThenBy(q => q.Key, StringComparer.Ordinal))
        {
            if (!p.Direct || p.Link != "acoustic" || p.Track.Medium != "surface"
                || !(Now - p.Track.AtSeconds is >= 16 and <= 120)) continue;
            _lastQuery = Now;
            _waiting = (id, ++_querySequence, Now);
            Send(id, new TrackQuery(_querySequence, Now), MessagePriority.Normal, "acoustic");
            Note($"acoustic ask {id} {_querySequence}");
            break;
        }
    }

    private void Assist(string from, TrackQuery q)
    {
        if (!Relays || !LinksNow.Contains("acoustic") || !_body.HasEstimate || _emergency is not null
            || q.Sequence <= 0 || !(Now - q.SentS is >= 0 and <= ReplyWindowS) || Now - _lastAnswer < 8
            || !_peers.TryGetValue(from, out var peer) || !peer.Direct || peer.Link != "acoustic"
            || peer.Track.Medium != "water" || !(Now - peer.Track.AtSeconds is >= 0 and <= 120)) return;
        _lastAnswer = Now;
        Send(from, new TrackAnswer(q.Sequence, MakeTrack()), MessagePriority.Normal, "acoustic");
        Note($"acoustic answer {from} {q.Sequence}");
    }

    // ---- Help for a vehicle that no longer trusts its position ----

    private const double AidStdM = 2.5, AidEveryS = 90, AidOffsetM = 30;
    private (string Peer, long Sequence, double At, bool Answered)? _aid;
    private double _unsureSince = -1, _lastHelp = double.NegativeInfinity;
    private long _aidSequence;
    private readonly List<FleetAidV1> _aidEvents = [];
    public FleetAidV1[]? DrainAid()
    {
        if (_aidEvents.Count == 0) return null;
        var events = _aidEvents.ToArray();
        _aidEvents.Clear();
        return events;
    }

    private void RecordAid(string requester, string helper, long sequence, string state, string why,
        string? messageId = null, double? until = null, double? forecast = null, double? eta = null,
        double? elapsed = null, double? drawn = null, double? before = null, double? after = null)
    {
        _aidEvents.Add(new FleetAidV1("PositionAssistance", requester, helper, sequence, Now, state, why,
            TaskId, messageId, until, forecast, eta, elapsed, drawn, before, after).WithFiniteEstimates());
    }

    private void AskForHelp()
    {
        if (_advanced && _aid is { } previous && Now - previous.At >= AidEveryS)
        {
            RecordAid(_config.VehicleId, previous.Peer, previous.Sequence, previous.Answered ? "WindowClosed" : "Expired", previous.Answered ? "ANSWERED" : "NO_REPLY");
            Note($"aid {previous.Peer} #{previous.Sequence} observation window closed, answered={previous.Answered}");
            _aid = null;
        }
        if (!Submerged || !_body.HasEstimate || _emergency is not null || _surfacing || !(_body.PositionStdM > AidStdM))
        {
            if (_aid is { } done && _body.PositionStdM < AidStdM * 0.7) {
                RecordAid(_config.VehicleId, done.Peer, done.Sequence, "WindowClosed", "POSITION_RECOVERED", after: _body.PositionStdM);
                Note($"position is good again, {_body.PositionStdM:F1} m, after asking {done.Peer}"); _aid = null; }
            _unsureSince = -1;
            return;
        }
        if (_unsureSince < 0) _unsureSince = Now;
        if (Now - _unsureSince < 10 || !LinksNow.Contains("acoustic") || _aid is { } last && Now - last.At < AidEveryS) return;
        var near = _peers.Where(p => p.Value.Direct && p.Value.Link == "acoustic" && p.Value.Track.Medium == "surface" && Now - p.Value.Track.AtSeconds < 120)
            .Where(p => !_advanced || _peerSensors.TryGetValue(p.Key, out var bulletin) && bulletin.Permits("transponder", Now))
            .Select(p => (p.Key, Score: _advanced
                ? AssistanceInbox.Bid(p.Value.Track.Offer, Flat(p.Value.Track.At(Now) - _body.Position), p.Value.Track.PositionStdM, Now - p.Value.Track.AtSeconds)
                : Flat(p.Value.Track.At(Now) - _body.Position)))
            .Where(p => double.IsFinite(p.Score)).OrderBy(p => p.Score).ThenBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key).FirstOrDefault();
        if (near is null) return;
        _aid = (near, ++_aidSequence, Now, false);
        RecordAid(_config.VehicleId, near, _aidSequence, "Requested", "POSITION_UNCERTAIN",
            $"{_config.VehicleId}-{_messageNumber + 1}", Now + 60, before: _body.PositionStdM);
        Note($"asks {near} for help: position known to {_body.PositionStdM:F1} m");
        Send(near, new AidRequest(_aidSequence, Math.Round(Now, 1), Math.Round(_body.Position.X, 1), Math.Round(_body.Position.Y, 1), Math.Round(_body.PositionStdM, 1)), MessagePriority.High, "acoustic");
    }

    /// <summary>The boat helps when that costs nobody else: without an order of the station it goes, otherwise it says why not.</summary>
    private void Help(string from, AidRequest a, string messageId)
    {
        if (!Relays || !LinksNow.Contains("acoustic") || a.Sequence <= 0 || !double.IsFinite(a.X + a.Y + a.StdM + a.AtSeconds)) return;
        if (!(Now - a.AtSeconds is >= 0 and < 60))
        {
            RecordAid(from, _config.VehicleId, a.Sequence, "Expired", "REQUEST_TTL", messageId, a.AtSeconds + 60);
            return;
        }
        if (_advanced)
        {
            bool known = _peers.TryGetValue(from, out var peer) && peer.Direct && peer.Link == "acoustic" &&
                Now - peer.Track.AtSeconds is >= 0 and < 60;
            if (_inbox.Check(from, a.Sequence, a.AtSeconds, Now, known) is { } reason)
            {
                RecordAid(from, _config.VehicleId, a.Sequence, "Ignored", reason, messageId);
                Note($"aid {from} #{a.Sequence} ignored {reason}");
                return;
            }
        }
        if (_advanced && (Math.Abs(a.X) > _config.AreaHalfM || Math.Abs(a.Y) > _config.AreaHalfM || a.StdM < 0))
        {
            RecordAid(from, _config.VehicleId, a.Sequence, "Rejected", "INVALID_POSITION", messageId);
            Send(from, new AidAnswer(a.Sequence, "INVALID_POSITION", 0), MessagePriority.High, "acoustic");
            return;
        }
        var target = new Vec3(a.X, a.Y, 0);
        double d = Math.Max(1, Flat(_body.Position - target)), reach = Math.Max(0, d - AidOffsetM);
        var goal = new Vec3(a.X + (_body.Position.X - a.X) * AidOffsetM / d, a.Y + (_body.Position.Y - a.Y) * AidOffsetM / d, 0);
        var cost = Energy.Cautious(_advanced && _body.KnowsPlace ? WayBetween(goal, _body.Position) + WayHome(goal) : reach + Math.Sqrt(Math.Pow(goal.X - _config.Home.X, 2) + Math.Pow(goal.Y - _config.Home.Y, 2)), _config.Home.X - _body.Position.X, _config.Home.Y - _body.Position.Y, 120);
        string no = _emergency is not null ? $"LOCAL_{_emergency}" : !_body.KnowsPlace || _body.PositionStdM > AidStdM ? "NO_POSITION" : _recalled ? "RECALLED" : _work is { Kind: not ("station" or "local") } w ? $"AT_WORK {w.Id}"
            : _body.RemainingWh - cost.EnergyWh - WaitAtHomeWh < PlanningReserve(_advanced ? Energy.Way(WayHome(goal), 0, RatesAct).EnergyWh : 0) ? "ENERGY" : reach > 0 && !HasWater(goal) ? "TOO_SHALLOW" : "";
        if (_advanced && no.Length == 0)
        {
            no = _work is { Kind: "local" } ? "BUSY" : reach < 5 || a.StdM < AidStdM ? "NOT_NEEDED"
                : Math.Abs(goal.X) > _config.AreaHalfM || Math.Abs(goal.Y) > _config.AreaHalfM ? "OUTSIDE_AREA"
                : Now - _started + cost.Seconds > _ability.MaxOperatingS ? "OPERATING_TIME" : "";
            Note(FormattableString.Invariant($"aid {from} #{a.Sequence} forecastWithReturnWh={cost.EnergyWh:F2}"));
        }
        double eta = reach / Math.Max(0.1, _ability.CruiseMps);
        RecordAid(from, _config.VehicleId, a.Sequence, "Evaluated", no.Length > 0 ? no : "FEASIBLE", messageId,
            a.AtSeconds + 60, cost.EnergyWh, eta);
        if (no.Length == 0) RecordAid(from, _config.VehicleId, a.Sequence, "Offered", "APPROACH", messageId, eta: eta);
        RecordAid(from, _config.VehicleId, a.Sequence, no.Length == 0 ? "Accepted" : "Rejected", no.Length == 0 ? "APPROACH" : no, messageId);
        Send(from, new AidAnswer(a.Sequence, no, no.Length > 0 ? 0 : Math.Round(reach / Math.Max(0.1, _ability.CruiseMps))), MessagePriority.High, "acoustic");
        if (no.Length > 0) { Note($"cannot help {from}: {no}"); return; }
        if (reach < 5 || Now - _lastHelp < 45 && _work?.Id == "local:assist") return; // Near enough: the next pings do it.
        _lastHelp = Now;
        Note($"goes to help {from}: {reach:F0} m");
        if (_work is not null) EndWork("Cancelled", "ASSISTS_PEER");
        _helping = (from, a.Sequence, _body.DrawnWh, Now);
        RecordAid(from, _config.VehicleId, a.Sequence, "Executing", "APPROACH", messageId);
        Local("assist", () => PlanStation(goal));
    }

    // ---- Obstacles that a peer found ----

    private readonly Dictionary<string, HazardNotice> _warnings = new(StringComparer.Ordinal);
    private readonly List<(Vec3 At, int Times, double Last)> _warnedOthers = [];

    private void Warn(Echo e, double at)
    {
        int known = _warnedOthers.FindIndex(w => Flat(w.At - e.P) < 8);
        if (known >= 0 && (_warnedOthers[known].Times >= 2 || Now - _warnedOthers[known].Last < 60)) return;
        if (_warnings.Values.Any(w => Flat(new Vec3(w.X, w.Y, 0) - e.P) < 8)) return; // It came from a peer. Nobody hears his own news again.
        if (known < 0) _warnedOthers.Add((e.P, 1, Now)); else _warnedOthers[known] = (e.P, _warnedOthers[known].Times + 1, Now);
        int number = known < 0 ? _warnedOthers.Count : known + 1;
        var notice = new HazardNotice($"{_config.VehicleId}-hazard-{number}", _config.VehicleId, Math.Round(at, 1), Math.Round(e.P.X, 1), Math.Round(e.P.Y, 1), Math.Round(e.R, 1), Math.Round(Math.Sqrt(_body.PositionStdM * _body.PositionStdM + 0.16), 1));
        foreach (string link in LinksNow) Send("BROADCAST", notice, MessagePriority.Normal, link);
    }

    private void Warned(HazardNotice h)
    {
        if (_ability.PoweredLift || h.SeenBy == _config.VehicleId || !double.IsFinite(h.X + h.Y + h.RadiusM + h.StdM) || h.RadiusM is <= 0 or > 60 || h.StdM is < 0 or > 5 || !(Now - h.AtSeconds is >= -1 and < 300)) return;
        var at = new Vec3(h.X, h.Y, 0);
        if (_warnings.ContainsKey(h.HazardId) || _config.Chart.Any(c => Math.Sqrt(Math.Pow(c.X - h.X, 2) + Math.Pow(c.Y - h.Y, 2)) < c.RadiusM + h.StdM + 1)) return;
        _warnings[h.HazardId] = h;
        if (_echoes.Any(e => e.Hits >= 3 && Flat(e.P - at) < e.R + 4)) return; // Known by own eyes.
        Note($"warned by {h.SeenBy} of an obstacle at ({h.X:F0},{h.Y:F0}), radius {h.RadiusM:F1} m");
        // It stays until its time is over or until an own look finds the place empty, also when the obstacle does not reach to the depth of this vehicle.
        Tell("warned:" + h.HazardId, at, h.RadiusM, Math.Max(0.4, h.StdM), Vec3.Zero, 600, false);
    }

    private void ReceiveAnswer(string from, TrackAnswer answer)
    {
        if (_waiting is not { } w || !Submerged || from != w.Peer || w.Sequence != answer.Sequence
            || !(Now - w.SentS is >= 0 and <= ReplyWindowS)
            || answer.Track is not { Medium: "surface", Way: not null } t || t.VehicleId != from
            || !(t.AtSeconds >= w.SentS && t.AtSeconds <= Now)
            || !double.IsFinite(t.Position.Length + t.Velocity.Length + t.PositionStdM + t.RadiusM + t.HalfHeightM)
            || t.PositionStdM < 0 || t.RadiusM <= 0 || t.HalfHeightM < 0 || t.Way.Length > 7
            || t.Way.Any(p => !double.IsFinite(p.X + p.Y + p.Z + p.AtSeconds))) return;
        _waiting = null;
        if (_peers.TryGetValue(from, out var old) && old.Track.AtSeconds >= t.AtSeconds)
        {
            Note($"acoustic superseded {from} {w.Sequence}");
            return;
        }
        _peers[from] = (t, Now, "acoustic", true);
        Note($"acoustic received {from} {w.Sequence}");
    }

    private void Talk()
    {
        if (!_body.HasEstimate) return;
        bool slow = LinksNow is ["acoustic"];
        OwnTrack = MakeTrack();
        if (Every("heartbeat", slow ? 12 : 3)) Send(_config.GroundId, Heartbeat(slow), MessagePriority.Normal);
        if (Every("track", slow ? 8 : 2)) Send("BROADCAST", OwnTrack, MessagePriority.Normal);
        // The submerged peer hears only the acoustic modem.
        if (LinksNow.Length > 1 && _peers.Any(q => q.Value.Track.Medium == "water" && Now - q.Value.HeardS < 120) && Every("track-water", 8)) Send("BROADCAST", OwnTrack, MessagePriority.Normal, "acoustic");
        if (_work is { } w && Now - w.LastReportS >= (slow ? 25 : 8)) ReportWork("Active", Activity);
        for (int i = 0; i < _unconfirmed.Count; i++)
            if (Now - _unconfirmed[i].At > (slow ? 30 : 15) * (1 + _unconfirmed[i].Times / 8))
            {
                Send(_config.GroundId, _unconfirmed[i].Report, MessagePriority.High);
                _unconfirmed[i] = (_unconfirmed[i].Report, Now, _unconfirmed[i].Times + 1);
                if (_unconfirmed[i].Times >= MostRepeats) _unconfirmed.RemoveAt(i);
                break; // One at a time: under water each word is dear.
            }
    }

    private static string N(double v, string format = "0.##") => v.ToString(format, CultureInfo.InvariantCulture);

    private FleetHeartbeat Heartbeat(bool brief)
    {
        var p = _body.Position;
        var back = ReturnForecast(RatesAct);
        var meta = new Dictionary<string, string>
        {
            ["t"] = N(Now), ["x"] = N(p.X, "0.0"), ["y"] = N(p.Y, "0.0"), ["z"] = N(p.Z, "0.0"), ["std"] = N(_body.PositionStdM, "0.0"),
            ["wh"] = N(_body.RemainingWh, "0.0"), ["backWh"] = N(SafeReturn().EnergyWh, "0.0"), ["backS"] = N(back.Seconds, "0"), ["rev"] = TaskRevision.ToString(CultureInfo.InvariantCulture)
        };
        if (!brief || Every("abilities", 60))
        {
            if (_relief is not null && _body.KnowsPlace && SecondsTo(new(_config.Home.X, _config.Home.Y, 0), _body.Position) is { } way) meta["homeS"] = N(way, "0");
            meta["domains"] = string.Join(',', _ability.Domains);
            meta["cruise"] = N(RatesAct ? Energy.MeasuredSpeedMps : Energy.NominalSpeedMps);
            meta["watts"] = N(RatesAct ? Energy.MeasuredMovingW : Energy.NominalMovingW, "0");
            meta["planWatts"] = N(Math.Max(Energy.NominalMovingW, Energy.MeasuredMovingW), "0");
            meta["reserveWh"] = N(ReserveWh, "0.0");
            meta["maxDepth"] = N(_ability.MaxDepthM);
        }
        return _identity.CreateHeartbeat(Submerged ? "Submerged" : "Autonomous", _emergency is null ? "OK" : "Warning", Math.Round(100 * _body.RemainingWh / _body.InitialWh, 1),
            TaskId ?? "", _emergency ?? Activity, headingDeg: Math.Round(_body.YawDeg), speedMps: Math.Round(Flat(_body.Velocity), 2),
            capabilities: brief && meta.Count < 10 ? [] : [.. _ability.Capabilities.Select(c => new VehicleCapability { Name = c, IsSimulated = true })], metadata: meta)
            with { TimestampUtc = new DateTimeOffset(_body.NowUtc, TimeSpan.Zero) };
    }

    private VehicleTrack MakeTrack()
    {
        var way = new List<TrackPoint>();
        double speed = Math.Max(0.1, Math.Min(RatesAct ? Energy.MeasuredSpeedMps : _ability.CruiseMps, _legSpeed ?? double.PositiveInfinity)), at = Now;
        var from = _body.Position;
        way.Add(new(Math.Round(at, 1), Math.Round(from.X, 1), Math.Round(from.Y, 1), Math.Round(from.Z, 1)));
        foreach (var p in _body.RemainingRoute)
        {
            double flat = Flat(p - from), tall = Math.Abs(p.Z - from.Z), leg = Math.Max(flat / speed, tall / Math.Max(0.05, _ability.VerticalMps));
            double left = FleetSeparation.HorizonSeconds - (at - Now), k = leg > left ? left / leg : 1;
            at += leg * k;
            var end = from + (p - from) * k;
            way.Add(new(Math.Round(at, 1), Math.Round(end.X, 1), Math.Round(end.Y, 1), Math.Round(end.Z, 1)));
            from = p;
            if (k < 1 || way.Count > 6) break;
        }
        Vec3 R(Vec3 v, int d) => new(Math.Round(v.X, d), Math.Round(v.Y, d), Math.Round(v.Z, d));
        return new(_config.VehicleId, Math.Round(Now, 2), R(_body.Position, 1), R(_body.Velocity, 2), _ability.RadiusM, _ability.HalfHeightM, Math.Round(_body.PositionStdM, 1),
            FleetSeparation.RankOf(_ability.ControlsHeight, _ability.PoweredLift), Submerged ? "water" : _ability.PoweredLift ? "air" : Rolls ? "ground" : "surface", Activity, [.. way])
        {
            SeeksGround = SeeksGround,
            SensorReport = _advanced && _sensors.Count > 0
                ? new(Now, [.. _sensors.Values.OrderBy(s => s.Kind, StringComparer.Ordinal).Take(64)]) : null,
            Offer = !_advanced ? null : new(Relays && LinksNow.Contains("acoustic"),
                _body.RemainingWh - ReserveWh - ReturnForecast(RatesAct).EnergyWh, _ability.CruiseMps, TaskId,
                _emergency ?? (_recalled || !_body.KnowsPlace || _work is { Kind: not "station" } ? "UNAVAILABLE" : null))
        };
    }

    // ---- Orders ----

    private void Obey(FleetCommand c)
    {
        if (_answered.TryGetValue(c.CommandId, out var before)) { Send(c.SourceNodeId, before, MessagePriority.High, id: $"{_config.VehicleId}-{++_messageNumber}"); return; } // The answer was lost.
        string? refusal;
        long revision = long.TryParse(c.Args.GetValueOrDefault("meta.revision"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long r) ? r : 0;
        string task = c.Args.GetValueOrDefault("missionId") ?? "";
        double until = Arg(c, "meta.executeUntil", double.NaN);
        if (_advanced && (c.SourceNodeId != _config.GroundId || c.TargetNodeId != _config.VehicleId)) return;
        if (c.IsExpired(new DateTimeOffset(_body.NowUtc, TimeSpan.Zero))) refusal = "EXPIRED";
        else if (c.CommandType == "CancelMission")
        {
            refusal = null;
            _over[task] = Math.Max(_over.GetValueOrDefault(task), revision);
            if (_next is { } n && n.Task == task && revision >= n.Revision) { _next = null; Note($"authority for {task} withdrawn"); }
            if (_work is { } w && w.Id == task && revision >= w.Revision)
            {
                Note($"task {task} cancelled by {c.SourceNodeId}");
                EndWork("Cancelled", "CANCELLED_BY_COORDINATOR");
            }
        }
        else if (_advanced && c.CommandType == "AuthorizeNext") refusal = "INCOMPATIBLE_AUTHORITY";
        else if (c.CommandType == "AuthorizeNext") refusal = Reserve(c, task, revision);
        else if (c.CommandType != "AssignMission") refusal = "UNKNOWN_COMMAND";
        else if (_advanced && (revision <= _over.GetValueOrDefault(task) || (_work?.Id == task && revision <= TaskRevision))) refusal = "STALE_REVISION";
        else if (_advanced && c.Args.GetValueOrDefault("missionType") is not ("return" or "recover") &&
            (!double.IsFinite(until) || until <= Now)) refusal = "EXECUTION_WINDOW_ENDED";
        else
        {
            refusal = Judge(c, revision) ?? Accept(c, task, revision);
            if (_advanced && refusal is null)
                _executionEnd = c.Args.GetValueOrDefault("missionType") is "return" or "recover" ? double.PositiveInfinity : until;
        }
        var result = new FleetCommandResult
        {
            ResultId = $"{_config.VehicleId}:{c.CommandId}", CommandId = c.CommandId, SourceNodeId = _config.VehicleId, TargetNodeId = c.SourceNodeId, Success = refusal is null,
            Status = refusal is null ? "Accepted" : "Rejected", FailureReason = refusal ?? "", Message = task, ProcessingStage = "VehicleAgent",
            TimestampUtc = new DateTimeOffset(_body.NowUtc, TimeSpan.Zero), Metadata = new Dictionary<string, string> { ["revision"] = revision.ToString(CultureInfo.InvariantCulture) }
        };
        _answered[c.CommandId] = result;
        Note($"order {task} r{revision}: {(refusal is null ? "accepted" : "refused, " + refusal)}");
        Send(c.SourceNodeId, result, MessagePriority.High);
    }

    private static double Arg(FleetCommand c, string key, double fallback = 0) =>
        double.TryParse(c.Args.GetValueOrDefault(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : fallback;

    /// <summary>The vehicle itself decides whether it can do a task. The station may be wrong about depth, energy or place.</summary>
    private string? Judge(FleetCommand c, long revision, Vec3? after = null, double workBefore = 0)
    {
        var safe = FleetCoordinationEngine.ResolvePartitionConflict(_emergency is not null && c.Args.GetValueOrDefault("missionType") is not ("return" or "recover"), false,
            _work?.Id == c.Args.GetValueOrDefault("missionId") ? _work!.Revision : 0, revision, false);
        if (!safe.RemoteCommandAccepted) return _emergency is not null ? $"LOCAL_{_emergency}" : "STALE_REVISION";
        if (!_body.HasEstimate) return "NO_POSITION";
        if (!_body.KnowsPlace && c.Args.GetValueOrDefault("missionType") is not ("return" or "recover")) return "NO_POSITION";
        string kind = c.Args.GetValueOrDefault("missionType") ?? "", domain = c.Args.GetValueOrDefault("meta.domain") ?? "";
        if (!_ability.Domains.Contains(domain)) return $"WRONG_DOMAIN_{domain}";
        foreach (string need in (c.Args.GetValueOrDefault("meta.needs") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
            if (!_ability.Capabilities.Contains(need)) return $"MISSING_{need}";
        double x = Arg(c, "targetX"), y = Arg(c, "targetY"), z = Arg(c, "meta.z");
        if (Math.Abs(x) > _config.AreaHalfM || Math.Abs(y) > _config.AreaHalfM) return "OUTSIDE_AREA";
        if (domain == "underwater" && z - _ability.HalfHeightM < -_ability.MaxDepthM) return "TOO_DEEP";
        if (kind == "verify" ? Ring(new(x, y, 0), LookRingM, 12, 0).All(q => !HasWater(q)) : kind == "station" && !HasWater(new(x, y, z))) return "TOO_SHALLOW";
        if (kind is "return" or "recover") return null;
        var from = after ?? _body.Position;
        double way = WayBetween(new(x, y, 0), from) + (after is null ? 0 : WayBetween(from, _body.Position)), home = WayHome(new(x, y, 0));
        var need_ = Energy.Way(way + home, Arg(c, "meta.workSeconds", 60) + workBefore, RatesAct);
        double costs = Energy.Cautious(way + home, _config.Home.X - _body.Position.X, _config.Home.Y - _body.Position.Y, Arg(c, "meta.workSeconds", 60) + workBefore).EnergyWh + WaitAtHomeWh;
        double required = PlanningReserve(_advanced ? Energy.Way(home, 0, RatesAct).EnergyWh : 0);
        if (_body.RemainingWh - Math.Max(costs, need_.EnergyWh) < required) return $"ENERGY_{N(_body.RemainingWh, "0")}_NEEDS_{N(Math.Max(costs, need_.EnergyWh) + required, "0")}";
        if (Now - _started + need_.Seconds > _ability.MaxOperatingS) return "OPERATING_TIME";
        // The station says until when everybody must be home. Whether that is enough is for the one who knows the way. The margin on the way back is the station's own.
        double homeBy = Arg(c, "meta.homeByS", double.PositiveInfinity);
        return Now + need_.Seconds + 0.25 * Energy.Way(home, 0, RatesAct).Seconds + 90 > homeBy ? "NOT_HOME_IN_TIME" : null;
    }

    // ---- How far it is, by the chart ----

    private ChartedWay? _homeWay;
    private (Vec3 To, ChartedWay Way)? _taskWay;

    private bool FreeWater(double x, double y)
    {
        double level = _ability.ControlsHeight ? TransitDepthZ : 0;
        foreach (var c in _config.Chart)
            if (c.TopZ > level - 1 && c.BottomZ < level + 1 && Math.Pow(c.X - x, 2) + Math.Pow(c.Y - y, 2) < Math.Pow(c.RadiusM + _ability.RadiusM + 1.5, 2)) return false;
        return HasWater(new(x, y, -1));
    }

    private double By(ChartedWay chart, Vec3 to, Vec3 from) => Math.Max(Flat(to - from) * 1.1, chart.From(from.X, from.Y) ?? 0);

    /// <summary>The way back leads around what the chart shows. A straight line through a ridge would call the vehicle home too late.</summary>
    private double WayHome(Vec3 from)
    {
        var home = new Vec3(_config.Home.X, _config.Home.Y, 0);
        if (_ability.PoweredLift || _config.Chart.Length == 0) return Flat(home - from) * 1.1;
        // Where the chart shows no way the vehicle is off its map; twice the straight line is then as good a guess as any.
        if (_relief is not null) return (To(home.X, home.Y).Seconds(from.X, from.Y) ?? 2 * Flat(home - from) / _ability.CruiseMps) * _ability.CruiseMps * 1.1;
        return By(_homeWay ??= new(home.X, home.Y, _config.AreaHalfM, FreeWater), home, from);
    }

    private double WayBetween(Vec3 to, Vec3 from)
    {
        if (_ability.PoweredLift || _config.Chart.Length == 0) return Flat(to - from);
        if (_taskWay is not { } known || Flat(known.To - to) > 0.5) _taskWay = known = (to, new(to.X, to.Y, _config.AreaHalfM, FreeWater));
        return By(known.Way, to, from);
    }

    // ---- Work that the coordinator authorized ahead ----

    private (FleetCommand Command, string Task, long Revision, string After, double UntilS, double MaxStdM)? _next;
    /// <summary>The highest revision of each task that is over for this vehicle, done or withdrawn. Whatever comes late or twice with it opens nothing.</summary>
    private readonly Dictionary<string, long> _over = new(StringComparer.Ordinal);
    private readonly List<(FleetTaskReport Report, double At, int Times)> _unconfirmed = [];
    /// <summary>Until when the vehicle may stay at its work without hearing anybody. It comes with an order and only an order can change it.</summary>
    private double _authorityUntil = double.NegativeInfinity;
    private double _authorityMaxStd;
    private bool ActsUnderAuthority => _authorityUntil > Now && _body.KnowsPlace && _body.PositionStdM <= _authorityMaxStd;

    private string? Reserve(FleetCommand c, string task, long revision)
    {
        double until = Arg(c, "untilS", double.NaN), std = Arg(c, "maxStdM", double.NaN);
        if (c.SourceNodeId != _config.GroundId) return "NOT_THE_COORDINATOR";
        if (!double.IsFinite(until) || !(std > 0)) return "AUTHORITY_INCOMPLETE";
        if (until <= Now) return "AUTHORITY_EXPIRED";
        if (revision <= _over.GetValueOrDefault(task) || (_next is { } known && known.Task == task && known.Revision > revision)) return "STALE_REVISION";
        string after = c.Args.GetValueOrDefault("after") ?? "";
        if (after == task) return "SAME_TASK";
        // The end of the task before may still be on its way to the station. Then this one can begin at once.
        bool over = _work is null && _over.ContainsKey(after);
        if (!over && _work?.Id != after) return "NOT_AT_THAT_TASK";
        if ((over ? Judge(c, revision) : Judge(c, revision, _work!.Target, 240)) is { } no) return no; // From where the present work ends, after that work.
        _next = (c, task, revision, after, until, std);
        (_authorityUntil, _authorityMaxStd) = (until, std);
        return null;
    }

    /// <summary>The present task is done. What was true when the authority came is checked again now, by the vehicle itself.</summary>
    private void BeginNext()
    {
        if (_next is not { } n) return;
        _next = null;
        string? no = Now >= n.UntilS ? "AUTHORITY_EXPIRED" : n.Revision <= _over.GetValueOrDefault(n.Task) ? "STALE_REVISION" : _emergency is not null || _surfacing || _recalled ? "NOT_FREE"
            : !(_body.PositionStdM <= n.MaxStdM) ? "POSITION_UNCERTAIN" : Judge(n.Command, n.Revision);
        no ??= Accept(n.Command, n.Task, n.Revision);
        if (no is not null)
        {
            Note($"does not begin {n.Task} by itself: {no}");
            Conclude(new(n.Task, n.Revision, _config.VehicleId, Math.Round(Now, 1), "Ended", 0, no, "Failed"));
            Rest();
            return;
        }
        Note($"begins {n.Task} r{n.Revision} by itself, authorized until {n.UntilS:F0} s");
        ReportWork("Active", "AUTHORIZED");
    }

    private void Conclude(FleetTaskReport r)
    {
        _over[r.TaskId] = Math.Max(_over.GetValueOrDefault(r.TaskId), r.Revision);
        Send(_config.GroundId, r, MessagePriority.High);
        Repeat(r);
    }

    private const int MostRepeats = 60;

    private void Repeat(FleetTaskReport r)
    {
        if (r.TaskId.StartsWith("local:", StringComparison.Ordinal)) return;
        _unconfirmed.RemoveAll(u => u.Report.TaskId == r.TaskId && u.Report.Revision <= r.Revision);
        _unconfirmed.Add((r, Now, 0));
    }

    private string? Accept(FleetCommand c, string task, long revision)
    {
        if (_work is { } old)
        {
            if (old.Id == task && old.Revision >= revision) return null;
            // The station asks anew for what is being done here because it lost the answer. The work goes on under the new number.
            if (old.Id == task && Flat(old.Target - new Vec3(Arg(c, "targetX"), Arg(c, "targetY"), 0)) < 3) { old.Revision = revision; return null; }
            EndWork("Cancelled", "REPLACED");
        }
        string kind = c.Args.GetValueOrDefault("missionType") ?? "";
        var target = new Vec3(Arg(c, "targetX"), Arg(c, "targetY"), Arg(c, "meta.z"));
        _work = new() { Id = task, Kind = kind, Revision = revision, AcceptedS = Now, LastReportS = Now, Target = target, TargetStdM = Math.Clamp(Arg(c, "meta.std", 1.5), 0.5, 15) };
        _steps.Clear();
        _stepBegun = false;
        _stepDone = 0;
        switch (kind)
        {
            case "survey": PlanSurvey(target, Arg(c, "meta.width", 100), Arg(c, "meta.height", 100)); break;
            case "verify": _knowledge.Expect(target); PlanVerify(target); break;
            case "inspect": _knowledge.Expect(target); PlanInspect(target); break;
            case "station": PlanStation(target); break;
            case "return" or "recover": _recalled = true; PlanReturn(target); break;
            default: _work = null; return "UNKNOWN_TASK_KIND";
        }
        if (kind is not ("return" or "recover")) _recalled = false;
        return null;
    }

    private void ReportWork(string state, string reason, string? outcome = null, Dictionary<string, string>? result = null)
    {
        if (_work is not { } w) return;
        w.LastReportS = Now;
        Progress = _steps.Count == 0 ? 0 : Math.Clamp(_stepDone / _steps.Count, 0, 1);
        if (_relief is not null)
        {
            if (w.Call is { } call) Say(call with { Revision = w.Revision }, Activity is "Way" or "Transit" or "Takeoff" or "TakeoffClear" or "WayHome" or "WayToPassage" or "Return" or "Deliver" ? SupportState.EnRoute : SupportState.Assisting, Activity, Math.Max(0, w.EndsAtS - Now));
            return;
        }
        Send(_config.GroundId, new FleetTaskReport(w.Id, w.Revision, _config.VehicleId, Math.Round(Now, 1), state, Math.Round(Progress, 2), reason, outcome, result),
            outcome is null ? MessagePriority.Normal : MessagePriority.High);
    }

    private void EndWork(string outcome, string reason, Dictionary<string, string>? result = null)
    {
        if (_work is not { } w) return;
        _executionEnd = double.PositiveInfinity;
        if (_relief is not null) { EndSupport(w, outcome, reason, result); return; }
        if (w.Id == "local:assist" && _helping is { } help)
        {
            Note(FormattableString.Invariant($"aid {help.Peer} #{help.Sequence} {outcome} {reason} elapsedS={Now-help.StartS:F1} drawnWh={_body.DrawnWh-help.StartWh:F3}"));
            RecordAid(help.Peer, _config.VehicleId, help.Sequence, outcome, reason,
                elapsed: Now - help.StartS, drawn: _body.DrawnWh - help.StartWh);
            _helping = null;
        }
        ReportWork("Ended", reason, outcome, result);
        Note($"task {w.Id} ended: {outcome} {reason}");
        // The end of a task must arrive. It is repeated, also beside new work, until the station confirms it.
        _over[w.Id] = Math.Max(_over.GetValueOrDefault(w.Id), w.Revision);
        Repeat(new(w.Id, w.Revision, _config.VehicleId, Math.Round(Now, 1), "Ended", 1, reason, outcome, result));
        bool goesOn = _next is { } n && outcome == "Completed" && n.After == w.Id;
        if (_next is not null && !goesOn) { var lost = _next.Value; _next = null; Conclude(new(lost.Task, lost.Revision, _config.VehicleId, Math.Round(Now, 1), "Ended", 0, "PRESENT_TASK_NOT_DONE", "Failed")); }
        _work = null;
        _steps.Clear();
        _legSpeed = null;
        Activity = "Ready";
        // Where a place was the task, the vehicle belongs there also after it, whatever moves it away for a while.
        _post = outcome == "Completed" && w.Kind is "station" or "return" or "recover" && Flat(w.Target - _body.Position) < 12 ? w.Target : null;
        // A vehicle that already lies at its place keeps the order it has. A new one would set it in motion again.
        if (_body.HasEstimate && !(_post is not null && !_ability.PoweredLift && _body.LegName == "FleetSettle")) Rest();
    }


    /// <summary>Waiting without a task. A floating vehicle keeps its place against the current; one that only its rotors hold circles or stays on the ground.</summary>
    private void Rest(bool here = false)
    {
        var p = _body.Position;
        if (!here && !_ability.PoweredLift)
        {
            if (_post is not { } post || Flat(post - p) > 60) _post = post = _relief is not null && !Rolls && !AtHome ? Berth(p) : p;
            p = new(post.X, post.Y, p.Z);
        }
        if (Rolls) { _body.Clear(); return; }
        if (_ability.PoweredLift)
        {
            // The first heights of an estimate may be meters wrong. Whoever stands on its feet does not circle.
            if (Up < 1.5 || _body.GearLoaded) { _body.Clear(); return; }
            // Nobody circles a few metres above the ground or the water.
            _body.Go("FleetLoiter", Ring(new(p.X, p.Y, Math.Max(p.Z, p.Z - Up + SearchUpM)), 25, 8, 0), 6, 4, true);
        }
        else _body.Hold("FleetHold", new(p.X, p.Y, _ability.ControlsHeight ? Math.Min(-0.15, p.Z) : 0));
    }

    // ---- Tasks as legs ----

    private double? _legSpeed;

    private Step Leg(string name, Func<IReadOnlyList<Vec3>> route, double tolerance, double? speed = null, double timeout = 900) => new(name, () =>
    {
        _legSpeed = speed;
        _body.Go("Fleet" + name, route(), tolerance, speed, false);
    }, () => _body.CompletedLegs > _legsBefore, timeout);

    private Step Height(string name, Func<double> z, double timeout = 240) => new(name, () => { _legSpeed = null; _body.Vertical("Fleet" + name, z()); }, () => _body.CompletedLegs > _legsBefore, timeout);

    /// <summary>Stays where it is until a condition holds.</summary>
    private Step Wait(string name, Func<bool> clear, double timeout) => new(name, () => { if (!_ability.PoweredLift) _body.Hold("Fleet" + name, _body.Position); }, clear, timeout);

    /// <summary>What "arrived" means for a kind of task, judged on the vehicle's own estimate. Passing by, stopping and holding a leg are the business of ArrivalRule.</summary>
    private (double Since, Vec3 At)? _rests;

    /// <summary>
    /// At the place and staying there: less than 0.8 m of way in four seconds. A hull that still creeps towards its place has not arrived, and one that
    /// has just begun to turn back to it is still slow but does not rest.
    /// </summary>
    private bool Rests(string kind, Vec3 at, double radiusM)
    {
        if (!Arrived(kind, at, radiusM) || (kind != "Landing" && _body.Repositions)) { _rests = null; return false; }
        if (_rests is not { } r || Flat(_body.Position - r.At) > 0.8) { _rests = (Now, _body.Position); return false; }
        return Now - r.Since >= 4;
    }

    private bool Arrived(string kind, Vec3 at, double radiusM)
    {
        if (!_body.KnowsPlace) return false;
        var p = _body.Position;
        double speed = _body.Velocity.Length;
        return Flat(p - at) <= radiusM && kind switch
        {
            // The barometer is noisy from one sample to the next, so the climb rate of an aircraft at rest is taken over a second.
            "Landing" => (_relief is null ? p.Z < 0.35 : _body.GearLoaded) && Math.Sqrt(Math.Pow(Flat(_body.Velocity), 2) + Math.Pow(ClimbOverASecond(), 2)) < 0.2,
            "Surface" => p.Z > -0.45 && speed < 0.4,
            _ => speed < 0.4 // Return and Hold: at the place and slow enough to stay.
        };
    }

    private double ClimbOverASecond()
    {
        for (int i = _trail.Count - 1; i >= 0; i--)
            if (Now - _trail[i].At >= 1) return (_body.Position.Z - _trail[i].Position.Z) / (Now - _trail[i].At);
        return _body.Velocity.Z;
    }

    /// <summary>The last step of a task that ends at a place. It is only done when the vehicle is there; otherwise the task fails and says so.</summary>
    private Step Settle(string kind, Vec3 at, double radiusM) => new("Settle" + kind,
        () => { if (kind == "Landing") _body.Clear(); else _body.Hold("FleetSettle", new(at.X, at.Y, _ability.ControlsHeight ? Math.Min(-0.15, _body.Position.Z) : 0)); },
        () => Rests(kind, at, radiusM), kind == "Landing" ? 20 : 120, kind != "Landing");

    private static Vec3[] Ring(Vec3 center, double radius, int points, double startDeg) =>
        [.. Enumerable.Range(0, points).Select(i => center + new Vec3(Math.Cos((startDeg + 360.0 * i / points) * Math.PI / 180), Math.Sin((startDeg + 360.0 * i / points) * Math.PI / 180), 0) * radius)];

    private const double LookRingM = 13, UnderKeelM = 1.2;

    /// <summary>
    /// Enough water at a place for this vehicle, by the chart. The four soundings around it count, the shallowest decides. Without a chart nothing is known against it.
    /// </summary>
    private bool HasWater(Vec3 q)
    {
        if (_ability.PoweredLift || _config.Depths is not { } d) return true;
        if (Rolls) return Ways().Free(q.X, q.Y);
        int c = Math.Clamp((int)Math.Floor((q.X - d.MinX) / d.StepM), 0, d.Columns - 2), r = Math.Clamp((int)Math.Floor((q.Y - d.MinY) / d.StepM), 0, d.GroundZ.Length / d.Columns - 2), i = r * d.Columns + c;
        double ground = Math.Max(Math.Max(d.GroundZ[i], d.GroundZ[i + 1]), Math.Max(d.GroundZ[i + d.Columns], d.GroundZ[i + d.Columns + 1]));
        return ground - _riseM + (_relief is null ? UnderKeelM : ReliefKeelM) < (_ability.ControlsHeight ? Math.Min(0, q.Z) : 0) - _ability.HalfHeightM;
    }

    /// <summary>A ring that begins at the point nearest to the vehicle and closes itself. Where a part of it has no water, the vehicle goes along the rest and back out to sea.</summary>
    private Vec3[] RingFromHere(Vec3 center, double radius, int points)
    {
        var fine = Ring(center, radius, 12, 0);
        if (Array.FindIndex(fine, q => !HasWater(q)) is >= 0 and int dry)
        {
            // Longest piece with water, from its nearer end.
            var best = new List<Vec3>();
            var piece = new List<Vec3>();
            for (int k = 1; k <= 12; k++)
            {
                if (HasWater(fine[(dry + k) % 12])) piece.Add(fine[(dry + k) % 12]);
                else piece = [];
                if (piece.Count > best.Count) best = [.. piece];
            }
            if (best.Count == 0) return [_body.Position];
            if (Flat(best[^1] - _body.Position) < Flat(best[0] - _body.Position)) best.Reverse();
            return [.. best];
        }
        double a = Math.Atan2(_body.Position.Y - center.Y, _body.Position.X - center.X) * 180 / Math.PI;
        var ring = Ring(center, radius, points, a);
        return [.. ring, ring[0]];
    }

    /// <summary>Two passes over the place, at right angles. The sensors look ahead, so a ring around it would show it only from the corner of the eye.</summary>
    private Vec3[] Cross(Vec3 center, double radius)
    {
        double a = Math.Atan2(_body.Position.Y - center.Y, _body.Position.X - center.X) * 180 / Math.PI;
        Vec3 At(double deg) => center + new Vec3(Math.Cos(deg * Math.PI / 180), Math.Sin(deg * Math.PI / 180), 0) * radius;
        Vec3[] ends = [At(a + 180), At(a + 90), At(a - 90)];
        return Array.Exists(ends, HasWater) ? Array.FindAll(ends, HasWater) : ends;
    }

    private void PlanSurvey(Vec3 c, double width, double height)
    {
        // In poor sight it flies lower, as far as the camera needs it: more legs, but each of them sees something.
        double alt = _visibilityM is { } far ? Math.Min(c.Z, Math.Max(MinSurveyHeightM, far / SightRanges)) : c.Z, swath = 2 * alt * Math.Tan(33 * Math.PI / 180) * 0.9;
        bool alongX = width >= height;
        double length = alongX ? width : height, across = alongX ? height : width;
        int passes = Math.Max(1, (int)Math.Ceiling((across - swath * 0.3) / swath));
        var route = new List<Vec3>();
        double side = Math.Sign(alongX ? _body.Position.Y - c.Y : _body.Position.X - c.X), along = Math.Sign(alongX ? _body.Position.X - c.X : _body.Position.Y - c.Y);
        if (side == 0) side = 1;
        if (along == 0) along = 1;
        for (int i = 0; i < passes; i++)
        {
            double off = side * across * (0.5 - (i + 0.5) / passes), a = along * length / 2, b = -a;
            route.Add(alongX ? new(c.X + a, c.Y + off, alt) : new(c.X + off, c.Y + a, alt));
            route.Add(alongX ? new(c.X + b, c.Y + off, alt) : new(c.X + off, c.Y + b, alt));
            along = -along;
        }
        if (_body.Position.Z < alt - 3) { _steps.Add(PadClear("TakeoffClear")); _steps.Add(Height("Takeoff", () => alt)); }
        _steps.Add(Leg("Survey", () => route, 9));
        _work!.Area = new(c, width, height);
        _steps.Add(new("Surveyed", () => EndWork("Completed", "ALL_LEGS_DONE", _work!.Area!.Result(_knowledge, _visibilityM)), () => true));
    }

    /// <summary>Assumed calibration of the cameras: at this many times its distance the sight begins to cost contrast. The share of frames that show a mark is that of the aerial camera in good sight.</summary>
    private const double SightRanges = 8, AerialFrameDetection = 0.75, MinSurveyHeightM = 15;
    private double? _visibilityM;
    private double SightShare(double rangeM) => _visibilityM is { } far ? Math.Clamp(far / (SightRanges * rangeM), 0.05, 1) : 1;
    private double FrameDetection(double heightM) => AerialFrameDetection * SightShare(Math.Max(1, heightM));

    /// <summary>
    /// What the camera of a survey really looked at. Flying all legs is not the same as having seen the area: without a known place, or with a camera that is gone,
    /// a part of it stays unseen, and the report says so.
    /// </summary>
    private sealed class SurveyedArea(Vec3 center, double width, double height)
    {
        private const double Cell = 10, HalfViewDeg = 33;
        private readonly int _columns = Math.Max(1, (int)Math.Round(width / Cell)), _rows = Math.Max(1, (int)Math.Round(height / Cell));
        /// <summary>For each cell the look that is open, and how likely no look and exactly one look would have shown a mark there.</summary>
        private readonly Dictionary<int, (double From, double Miss, double None, double One)> _seen = [];
        private double _poorest = 1;
        private Vec3 Middle(int i) => new(center.X - width / 2 + (i % _columns + 0.5) * width / _columns, center.Y - height / 2 + (i / _columns + 0.5) * height / _rows, 0);

        /// <summary>A mark counts from its second look on, so a place is only seen as far as two looks would have shown a mark, with the sight there was.</summary>
        /// <param name="detection">Chance that one frame shows a mark, from the calibration of the camera, its height and the sight that it measures.</param>
        public void Look(Vec3 from, double at, double detection)
        {
            double radius = from.Z * Math.Tan(HalfViewDeg * Math.PI / 180);
            _poorest = Math.Min(_poorest, detection);
            for (int i = 0; i < _columns * _rows; i++)
            {
                if (Flat(Middle(i) - from) > radius) continue;
                var s = _seen.TryGetValue(i, out var known) ? known : (From: at, Miss: 1, None: 1, One: 0);
                if (at - s.From >= LookS) s = Close(s) with { From = at };
                _seen[i] = s with { Miss = s.Miss * (1 - detection) };
            }
        }

        private static (double From, double Miss, double None, double One) Close((double From, double Miss, double None, double One) s) =>
            (s.From, 1, s.None * s.Miss, s.One * s.Miss + s.None * (1 - s.Miss));

        /// <summary>How likely a mark in this cell would have been noticed.</summary>
        private double Seen(int i) => _seen.TryGetValue(i, out var s) && Close(s) is var end ? 1 - end.None - end.One : 0;

        public Dictionary<string, string> Result(ObservationStore knowledge, double? visibilityM)
        {
            var gaps = Enumerable.Range(0, _columns * _rows).Where(i => Seen(i) < 0.9).Select(Middle).ToArray();
            var r = new Dictionary<string, string> { ["coverage"] = N(1 - (double)gaps.Length / (_columns * _rows)), ["quality"] = N(Enumerable.Range(0, _columns * _rows).Average(Seen)) };
            if (visibilityM is { } far) r["visibility"] = N(far, "0");
            // In view, but not well enough: another flight at another time may help.
            if (gaps.Length > 0 && _poorest < 0.9 * AerialFrameDetection) r["limitedBy"] = "sight";
            if (gaps.Length > 0)
            {
                double west = gaps.Min(g => g.X), east = gaps.Max(g => g.X), south = gaps.Min(g => g.Y), north = gaps.Max(g => g.Y);
                r["gap"] = string.Join(',', new[] { (west + east) / 2, (south + north) / 2, east - west + Cell, north - south + Cell }.Select(v => N(v, "0")));
            }
            // The sights themselves were single messages, and one of them may be lost. The report is repeated until it is answered.
            var marks = knowledge.Tracks.Where(t => (t.CountOf("aerial-camera") >= 2 && t.LogOddsOf("aerial-camera") > 0) || t.IsLasting("aerial-camera")).OrderByDescending(t => t.LastSeconds).Take(20);
            r["marks"] = string.Join(';', marks.Select(t => $"{N(t.Position.X, "0.0")},{N(t.Position.Y, "0.0")},{N(t.PositionStdM, "0.0")},{N(t.LogOddsOf("aerial-camera"))},{t.CountOf("aerial-camera")}"));
            r["hits"] = string.Join(';', marks.Select(t => t.SightsOf("aerial-camera").Hits));
            return r;
        }
    }

    private void PlanVerify(Vec3 c)
    {
        const double ring = LookRingM;
        _work!.Sensor = "surface-camera";
        _steps.Add(Leg("Approach", () => [Toward(c, ring, 0) is var q && HasWater(q) ? q : RingFromHere(c, ring, 3)[0]], 4));
        _steps.Add(new("Look", () => { _legSpeed = 1.2; _body.Go("FleetLook", RingFromHere(c, ring, 3), 3, 1.2, false); }, () => Decided(c) || _body.CompletedLegs > _legsBefore, 240));
        _steps.Add(new("LookAgain", () => { if (!Decided(c)) _body.Go("FleetLookAgain", RingFromHere(c, 9, 4), 2.5, 1.0, false); }, () => Decided(c) || _body.CompletedLegs > _legsBefore, 240));
        _steps.Add(Search(c, 0, 2.5, 1.0));
        _steps.Add(new("Judge", () => Finish(c), () => true));
    }

    private void PlanInspect(Vec3 c)
    {
        const double ring = 6.5;
        _work!.Sensor = "sonar";
        double inspectZ = Math.Max(c.Z, -_ability.MaxDepthM + _ability.HalfHeightM + 0.3);
        if (_body.Position.Z > TransitDepthZ + 1.5) _steps.Add(Height("Dive", () => TransitDepthZ));
        _steps.Add(Leg("Transit", () => [Toward(c, ring, TransitDepthZ)], 2.5));
        _steps.Add(new("AtPlace", () => _work!.AtPlaceS = Now, () => true));
        _steps.Add(Height("Descend", () => inspectZ, 180));
        _steps.Add(new("Inspect", () => { _legSpeed = 0.45; _body.Go("FleetInspect", Cross(new(c.X, c.Y, inspectZ), ring), 1.2, 0.45, false); },
            () => Decided(c) || _body.CompletedLegs > _legsBefore, 300));
        _steps.Add(new("InspectAgain", () => { if (!Decided(c)) _body.Go("FleetInspectAgain", Cross(new(c.X, c.Y, inspectZ), ring + 3), 1.2, 0.45, false); }, () => Decided(c) || _body.CompletedLegs > _legsBefore, 300));
        _steps.Add(Search(c, inspectZ, 1.5, 0.45));
        _steps.Add(new("Judge", () => Finish(c), () => true));
    }

    private void PlanStation(Vec3 c)
    {
        double z = !_ability.ControlsHeight ? 0 : _ability.PoweredLift ? Math.Max(15, c.Z) : Math.Min(c.Z, -0.15);
        if (_ability.ControlsHeight && !_ability.PoweredLift && z < TransitDepthZ + 1.5 && _body.Position.Z > TransitDepthZ + 1.5) _steps.Add(Height("Dive", () => TransitDepthZ));
        _steps.Add(Leg("Reposition", () => [new(c.X, c.Y, z)], 4));
        _steps.Add(Settle("Hold", new(c.X, c.Y, z), 5));
        _steps.Add(new("Arrived", () => EndWork("Completed", "ON_STATION"), () => true));
    }

    private void PlanReturn(Vec3 c)
    {
        if (_ability.PoweredLift)
        {
            double high = _relief is null ? Math.Max(18, Math.Min(_body.Position.Z, 40)) : RidgeZ(_body.Position, c) + 30;
            // A few meters beside its place a short hop is enough. All the way up and down would take energy that is better kept.
            bool hop = _relief is not null && _body.GearLoaded && Flat(_body.Position - c) < 15;
            if (hop) high = Floor + 6;
            if (Up < 1.5 || _relief is not null && _body.GearLoaded)
            {
                if (_body.KnowsPlace && (_relief is null ? _body.Position.Z < 0.35 : _body.GearLoaded) && Flat(_body.Position - c) <= 3.5)
                {
                    // On the ground at its place, but "landed" is only said by the same rule as after a landing.
                    _landAt = c;
                    _steps.Add(Settle("Landing", c, 3.5));
                    _steps.Add(new("Home", () => EndWork("Completed", "ALREADY_LANDED"), () => true));
                    return;
                }
                _steps.Add(PadClear("TakeoffClear"));
                _steps.Add(Height("Takeoff", () => high));
            }
            // It costs nearly as much to stay in the air as to go fast there. Whoever has to come home for its battery takes less out of it at a higher speed.
            _steps.Add(Leg("Return", () => [new(c.X, c.Y, high)], 6, _relief is not null && _emergency == "ENERGY_RETURN" ? FleetVehicleSettings.HurryShare * _ability.CruiseMps : null));
            // Its own height: the legs read theirs when they begin, so one variable for both would take the flight over the mountains down to the pad.
            double above = _relief is null ? high : hop ? Floor + 6 : Floor + 18;
            _steps.Add(Leg("AbovePad", () => [new(c.X, c.Y, above)], 1.5, 1.2, 200));
            PlanLanding(c);
        }
        else if (_ability.ControlsHeight)
        {
            if (_body.Position.Z < -1.5 && _body.Position.Z < TransitDepthZ - 1.5) _steps.Add(Height("Ascend", () => TransitDepthZ));
            _steps.Add(Leg("ToRecovery", () => [new(c.X, c.Y, Math.Min(-0.15, _body.Position.Z < -2 ? TransitDepthZ : -0.15))], 3));
            _steps.Add(SurfaceClear());
            _steps.Add(Height("Surface", () => -0.12, 240));
            // Up here satellites tell where it really came up.
            _steps.Add(Leg("ToMeetingPoint", () => [new(c.X, c.Y, -0.15)], 3));
            _steps.Add(Settle("Surface", c, 5));
            _steps.Add(new("Recovered", () => EndWork("Completed", "SURFACED_AT_RECOVERY"), () => true));
        }
        else
        {
            _steps.Add(Leg("Return", () => [new(c.X, c.Y, 0)], 3));
            _steps.Add(Settle("Return", c, 4));
            _steps.Add(new("Docked", () => EndWork("Completed", "AT_DOCK"), () => true));
        }
    }

    private Vec3 Toward(Vec3 c, double standOff, double z)
    {
        double dx = _body.Position.X - c.X, dy = _body.Position.Y - c.Y, d = Math.Max(0.1, Math.Sqrt(dx * dx + dy * dy));
        return new(c.X + dx / d * standOff, c.Y + dy / d * standOff, z);
    }

    /// <summary>Nothing known near the place where the vehicle wants to come up, now or in the time that this takes.</summary>
    private Step SurfaceClear() => Wait("SurfacingAreaClear", () => ClearAbove(12), 180);
    private Step PadClear(string name) => Wait(name, () => ClearAbove(8), 180);

    private bool ClearAbove(double radius)
    {
        var p = _body.Position;
        double takes = Math.Abs(p.Z) / Math.Max(0.1, _ability.VerticalMps) + 5;
        foreach (var (id, peer) in _peers)
        {
            if (Now - peer.HeardS > 60) continue;
            for (double t = 0; t <= takes; t += 5)
                if (Flat(peer.Track.At(Now + t) - p) < radius + peer.Track.RadiusM + peer.Track.PositionStdM + 0.05 * (Now - peer.Track.AtSeconds) && (_ability.PoweredLift || peer.Track.Medium != "air"))
                {
                    if (Every("blocked:" + id, 15)) Note($"waits: {id} is {Flat(peer.Track.Position - p):F0} m away");
                    return false;
                }
        }
        return true;
    }

    private void RunSteps()
    {
        if (_work is not { } w || _steps.Count == 0) return;
        int index = (int)_stepDone;
        if (index >= _steps.Count) return;
        var step = _steps[index];
        if (!_stepBegun)
        {
            (_stepBegun, _stepStart, _legsBefore) = (true, Now, _body.CompletedLegs);
            Activity = step.Name;
            step.Begin();
            if (!ReferenceEquals(_work, w)) return;
            if (step.TimeoutS > 1 && step.Name != "Judge") ReportWork("Active", step.Name);
        }
        if (step.Done())
        {
            _blocks = 0;
            if (!ReferenceEquals(_work, w)) return;
            _stepDone = index + 1;
            _stepBegun = false;
            Progress = _stepDone / _steps.Count;
            if (_stepDone >= _steps.Count && _work is not null) EndWork("Completed", "ALL_LEGS_DONE");
        }
        else if (Now - _stepStart > step.TimeoutS) EndWork("Failed", $"TIMEOUT_{step.Name}");
        else if (!_body.HasLeg && Now - _stepStart > 2 && _body.CompletedLegs == _legsBefore && step.NeedsLeg && !step.Name.EndsWith("Clear", StringComparison.Ordinal))
        {
            // The task authority dropped the leg, for example after a time without navigation. It starts again from here.
            if (_blockedSince < 0) _blockedSince = Now;
            if (Now - _blockedSince > 3)
            {
                // A place to wait at need not be exact. When something lies on it, the vehicle waits where it is.
                if (++_blocks >= 3 && w.Kind == "station") { _blocks = 0; EndWork("Completed", "NEAR_STATION_BLOCKED"); return; }
                Note($"{step.Name} begins again");
                // Whoever came down on the way has to take off first.
                if (_relief is not null && _ability.PoweredLift && _body.GearLoaded && step.Name == "Return") { _steps.Clear(); _stepDone = 0; PlanReturn(new(_config.Home.X, _config.Home.Y, _config.Home.Z)); }
                (_stepBegun, _blockedSince) = (false, -1);
            }
        }
        else _blockedSince = -1;
    }

    // ---- What the sensors say about a place ----

    /// <summary>Log odds at which a vehicle stops looking (1.5 % error), and below which it does not claim an answer (5 %).</summary>
    private const double Certain = 4.2, Answer = 3.0;

    /// <summary>How well the vehicle and the station together know where to look.</summary>
    private double SearchStdM(Work w) => Math.Sqrt(Math.Pow(_body.PositionStdM, 2) + Math.Pow(w.TargetStdM, 2));

    /// <summary>
    /// "Nothing there" needs one of two things: something was seen and it is not what is looked for, or the vehicle has looked at nearly all of the places where
    /// the object could be. Without either the answer stays open.
    /// </summary>
    private bool MayRefute(Work w, ObservationTrack? t)
    {
        if (t is not null && t.EvidenceOf(_config.VehicleId, w.Sensor).Any(e => e.IsSight)) return true;
        return w.Absence is { } a && a.LogRatio(SearchStdM(w)) <= -Answer;
    }

    private const int MaxSearches = 8;
    /// <summary>Time for the search. What is open after it is answered with "inconclusive", not with a failed task.</summary>
    private const double SearchS = 240;

    /// <summary>Goes to the most likely place that it has not looked at yet. False when there is none or the question is answered.</summary>
    private bool SearchOn(Vec3 c, double z, double toleranceM, double speedMps)
    {
        if (_work is not { Absence: { } a } w || Decided(c) || w.Searches >= MaxSearches) return false;
        if (Evidence(c) is { } t && OddsOf(t, w.Sensor) >= Answer) return false;
        if (a.LogRatio(SearchStdM(w)) <= -Certain || a.NextSpot(SearchStdM(w)) is not { } spot || !HasWater(spot)) return false;
        if (w.Searches++ == 0) Note($"looks on around {w.Id}: {Math.Exp(a.LogRatio(SearchStdM(w))) * 100:F0} % of where it may be was not seen, position known to {_body.PositionStdM:F1} m");
        _legSpeed = speedMps;
        _body.Go("FleetSearch", [spot with { Z = z }], toleranceM, speedMps, false);
        return true;
    }

    private Step Search(Vec3 c, double z, double toleranceM, double speedMps)
    {
        int legs = 0;
        bool goes = false;
        double since = double.NaN;
        void Next() => (legs, goes) = (_body.CompletedLegs, SearchOn(c, z, toleranceM, speedMps));
        return new("Search", () => { since = Now; Next(); }, () =>
        {
            if (!goes || Decided(c) || Now - since > SearchS) return true;
            if (_body.CompletedLegs > legs) Next();
            return !goes;
        }, 300, false);
    }

    private bool Decided(Vec3 at)
    {
        if (_work is not { } w || Evidence(at) is not { } t) return false;
        double odds = OddsOf(t, w.Sensor);
        // An inspection answers what lies there, so it is not over while the object has no name.
        return (odds <= -Certain && MayRefute(w, t)) || (odds >= Certain && t.AspectSpanDeg(w.Sensor) >= 40 && (w.Kind != "inspect" || KindAt(w.Target) is not null));
    }

    private double OddsOf(ObservationTrack t, string sensor) => sensor == "sonar" ? t.LogOddsOf("sonar") + t.LogOddsOf("underwater-camera") : t.LogOddsOf(sensor);

    /// <summary>What the camera recognised, and where. It outlives the task, because the station may ask for the same place again.</summary>
    private readonly List<(Vec3 At, string Label)> _names = [];
    private string? KindAt(Vec3 target) => _names.Where(n => Flat(n.At - target) < 12).GroupBy(n => n.Label).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).FirstOrDefault()?.Key;

    private ObservationTrack? Evidence(Vec3 at) => _knowledge.Nearest(at, 14);

    private void Finish(Vec3 at)
    {
        var w = _work!;
        var t = Evidence(at);
        double odds = t is null ? 0 : OddsOf(t, w.Sensor);
        string verdict = odds >= Answer ? "confirmed" : odds <= -Answer && MayRefute(w, t) ? "refuted" : "inconclusive";
        var result = new Dictionary<string, string> { ["verdict"] = verdict, ["odds"] = N(odds), ["looks"] = (t?.CountOf(w.Sensor) ?? 0).ToString(CultureInfo.InvariantCulture), ["ownStd"] = N(_body.PositionStdM, "0.0") };
        if (w.AtPlaceS is { } began) result["atPlaceS"] = N(Now - began, "0");
        if (w.Absence is { } absence) result["unseen"] = N(Math.Exp(absence.LogRatio(SearchStdM(w))));
        // A mark that turned out to be something else has a place too, and whoever stood before it knows that place best.
        bool sighted = t is not null && t.EvidenceOf(_config.VehicleId, w.Sensor).Any(e => e.IsSight);
        if (t is not null && verdict == "refuted" && sighted) (result["x"], result["y"], result["std"]) = (N(t.Position.X, "0.0"), N(t.Position.Y, "0.0"), N(t.PositionStdM, "0.0"));
        if (t is not null && verdict == "confirmed")
        {
            (result["x"], result["y"], result["std"]) = (N(t.Position.X, "0.0"), N(t.Position.Y, "0.0"), N(t.PositionStdM, "0.0"));
            if (KindAt(w.Target) is { } kind) result["kind"] = kind;
            if (_body.HeightOverGroundM is { } h && Submerged) result["groundZ"] = N(_body.Position.Z - h, "0.0");
        }
        Note($"judged {w.Id}: {verdict} with log odds {odds:F1}");
        EndWork("Completed", verdict.ToUpperInvariant(), result);
    }

    /// <summary>Spread of the score that a sensor model declares for a range, as a calibration would give it. The aerial view alone tells little about what a mark is.</summary>
    private static double LogRatio(string sensor, double score, double range, double height) => sensor switch
    {
        "aerial-camera" => 0.35 * 2 * score / Math.Pow(1.0 + height / 60, 2),
        "surface-camera" => 2 * score / Math.Pow(0.9 + range / 25, 2),
        "sonar" => 2 * score / Math.Pow(0.7 + 4.5 * range / 30, 2),
        "underwater-camera" => 2 * score / Math.Pow(0.7 + 1.4 * range / 6, 2),
        _ => 0
    };

    private (Vec3 Position, double Yaw)? PoseAt(double at)
    {
        for (int i = _trail.Count - 1; i >= 0; i--)
            if (_trail[i].At <= at + 0.026) return at - _trail[i].At > 0.3 ? null : (_trail[i].Position, _trail[i].Yaw);
        return null;
    }

    private void Sense(FleetReturnV1[] returns, string[] swept, double at)
    {
        // Data belongs to the pose of its own time. Late data without a pose is of no use.
        if (!_body.HasEstimate || PoseAt(at) is not { } pose) { if (Every("no-pose", 10)) Note("sensor data without a pose dropped"); return; }
        Vec3 Place(FleetReturnV1 r)
        {
            double b = (pose.Yaw + r.BearingDeg) * Math.PI / 180, e = r.ElevationDeg * Math.PI / 180, flat = r.RangeM * Math.Cos(e);
            return pose.Position + new Vec3(Math.Cos(b) * flat, Math.Sin(b) * flat, r.RangeM * Math.Sin(e));
        }
        if (_work?.Area is { } area && swept.Contains("aerial-camera"))
        {
            double up = _relief is null ? pose.Position.Z : Math.Max(1, pose.Position.Z - Math.Max(0, ChartZ(pose.Position.X, pose.Position.Y)));
            area.Look(pose.Position with { Z = up }, at, FrameDetection(up));
        }
        foreach (var r in returns)
            switch (r.Kind)
            {
                case "obstacle": Track(r, pose, at); break;
                case "mark" or "object": Observe(r, Place(r), pose, at); break;
                case "deck": SeeDeck(r, pose, at, Place(r)); break;
                case "bottom": Sound(r, at); break;
                case "transponder" when !_independent && r.Label is { } peer:
                    var p = Place(r);
                    double std = Math.Sqrt(Math.Pow(_body.PositionStdM, 2) + Math.Pow(0.6 + 0.004 * r.RangeM, 2) + Math.Pow(r.RangeM * 0.021, 2));
                    if (_body.PositionStdM < 3) Send(peer, new NavigationFix($"{_config.VehicleId}:fix:{Math.Round(at, 2)}", peer, _config.VehicleId, Math.Round(at, 2), Math.Round(p.X, 2), Math.Round(p.Y, 2), Math.Round(std, 2)), MessagePriority.High, "acoustic");
                    break;
            }
        SeeFreePlaces(returns, swept, pose);
        if (_relief is not null) { SenseRelief(returns, swept, pose, at, Place); return; }
        // A look at the place in question that shows nothing is evidence too. One empty frame is not: also a real object gives no return in each of them.
        if (_work is { Sensor: { Length: > 0 } sensor } w && swept.Contains(sensor))
        {
            double spread = SearchStdM(w), far = sensor == "sonar" ? 12 : Math.Min(20, 20 * SightShare(45));
            bool InView(Vec3 spot)
            {
                double dx = spot.X - pose.Position.X, dy = spot.Y - pose.Position.Y, d = Math.Sqrt(dx * dx + dy * dy), off = Math.Abs(Norm(Math.Atan2(dy, dx) * 180 / Math.PI - pose.Yaw));
                return d < far && (sensor == "sonar" ? off < 55 && Math.Abs(w.Target.Z - pose.Position.Z) < 5 : off < 38);
            }
            var absence = w.Absence ??= new(w.Target, spread * 1.3); // It may know its place less well before it is done.
            if (_blank.Task != w.Id || at - _blank.From > LookS + 2)
            {
                if (_blank.Task == w.Id) absence.EndLook(false);
                _blank = (w.Id, at, 0, false);
            }
            absence.Frame(InView);
            _blank = _blank with { Frames = _blank.Frames + 1, Hit = _blank.Hit || returns.Any(r => r.Sensor == sensor && r.Kind is "mark" or "object" && Flat(Place(r) - w.Target) < AbsenceEvidence.ReachM(spread)) };
            if (at - _blank.From < LookS) return;
            absence.EndLook(!_blank.Hit);
            double said = Math.Max(-ObservationStore.MaxBeliefPerSensor, absence.LogRatio(spread)), more = said - w.AbsenceTold;
            if (!_blank.Hit && more < -0.05)
            {
                w.AbsenceTold = said;
                var from = pose.Position - w.Target;
                Share(new($"{_config.VehicleId}:{sensor}:{++_messageNumber}", _config.VehicleId, sensor, sensor, Math.Round(_blank.From, 2), "map", w.Target, 6, Math.Round(more, 3), "geometric-model/no-return", at + 1800,
                    Math.Atan2(from.Y, from.X) * 180 / Math.PI, Flat(from)));
            }
            _blank = default;
        }
    }

    // ---- Moving out of the way ----

    private const double EvadeHorizonS = 25, EvadeNearM = 35, TurnDegPerS = 25;
    private double _evadeSince = -1, _evadeQuiet = -1, _evadeChecked = -1;
    private bool _evadeRests, _drifts;
    private string _evading = "";
    private Vec3 _evadeGoal;
    public int Evasions { get; private set; }

    /// <summary>
    /// The planner leads around obstacles on the way to a goal. A vehicle that waits or turns has no way that could be bent, so something else must take it
    /// out of the way of a boat. It looks ahead with all boats around it, takes the place that keeps the greatest distance from them, and goes there without
    /// slowing down. It leaves that choice only for a clearly better one, because a vehicle that hesitates stays where it is.
    /// </summary>
    private bool Evade()
    {
        if (!_body.HasEstimate || _ability.PoweredLift || Rolls || _body.Position.Z < -3) return false;
        bool evading = _evadeSince >= 0, moving = Flat(_body.Velocity) > 0.3, near = false;
        if (_body.CanSteer == _drifts)
        {
            _drifts = !_body.CanSteer;
            Note(_drifts ? "drives cannot steer the vehicle: keeps clear with what is left" : "steers again");
        }
        if (_drifts)
        {
            // A course to a free place needs a vehicle that can hold one. The control looks for a way with the thrust that is left, against the same boats.
            if (evading) (_evadeSince, _evadeQuiet, _stepBegun, _evadeRests) = (-1, -1, false, false);
            return false;
        }
        string? worst = null;
        double soonest = double.PositiveInfinity;
        List<(Vec3 P, Vec3 V, double R)> boats = [];
        void Look(string id, Vec3 p, Vec3 v, double r, double std)
        {
            var d = p - _body.Position;
            if (Flat(d) > 150) return;
            boats.Add((p, v, r + _ability.RadiusM + Math.Min(3, std)));
            if (Flat(v) < 0.4) return;
            // Who only waits can keep the distance that a boat needs for a turn that it tells nobody.
            double need = r + _ability.RadiusM + Math.Min(3, std) + 4 + (evading ? 2 : 0) + (_work is null && !moving ? 10 : 0);
            // It comes nearer and would pass close to this place: the vehicle must not go back yet.
            if (Flat(d) < EvadeNearM + r && d.X * v.X + d.Y * v.Y < 0 && Math.Abs(d.X * v.Y - d.Y * v.X) / Flat(v) < need + 6) near = true;
            void Pass(Vec3 u, double margin)
            {
                double uu = u.X * u.X + u.Y * u.Y, t = uu < 0.01 ? 0 : -(d.X * u.X + d.Y * u.Y) / uu;
                if (t <= 0 || t > EvadeHorizonS) return;
                double miss = Math.Sqrt(Math.Pow(d.X + u.X * t, 2) + Math.Pow(d.Y + u.Y * t, 2));
                if (miss < need - margin && t < soonest) (soonest, worst) = (t, id);
            }
            // Once if the vehicle stays here, once if it goes on as it does. On the way the planner has room to act, so only a real threat counts.
            if (!moving || evading) Pass(v, 0);
            if (moving) Pass(v - _body.Velocity, 2.5);
        }
        // A boat that tells its own course knows it better than a few seconds of echoes from its long hull do.
        bool Told(Echo e) => _peers.Any(q => q.Key.StartsWith("contact:", StringComparison.Ordinal) && Now - q.Value.Track.AtSeconds < 15 && Flat(q.Value.Track.At(Now) - e.P) < 6 + e.R);
        foreach (var e in _echoes)
        {
            if (e.Hits <= 6 || e.Explained is not null || Told(e)) continue;
            double unseen = Now - e.Last;
            // Whatever left the picture still comes the same way. A diver turned aside, lost the trunk out of its sonar, went back to its place, and was hit there.
            if (unseen < 2 ? Now - e.First > 2 : DriftsOn(e)) Look(e.Id, e.P + e.V * unseen, e.V, e.R, 0.5 + 0.06 * Math.Max(0, unseen - 2));
        }
        foreach (var (id, p) in _peers)
        {
            if (Now - p.Track.AtSeconds > 15 || p.Track.Medium == "air" || p.Track.Position.Z < -3) continue;
            if (OwnTrack is { } own && !id.StartsWith("contact:", StringComparison.Ordinal) && !FleetSeparation.MustGiveWay(own, p.Track)) continue;
            Look(id, p.Track.At(Now), p.Track.Velocity, p.Track.RadiusM, p.Track.PositionStdM);
        }
        if (!evading && worst is null) return false;
        if (worst is not null && (!evading || Now - _evadeChecked > 1.5))
        {
            _evadeChecked = Now;
            var here = _body.Position;
            double speed = _ability.CruiseMps * 0.85;
            // Smallest distance to any boat on the way to a place and while waiting there. Turning towards it takes time first, and all that time the water carries the vehicle.
            var set = _body.DriftMps with { Z = 0 };
            double Room(Vec3 goal)
            {
                var way = goal - here;
                double length = Flat(way), turn = length < 1 ? 0 : Math.Abs(Norm(Math.Atan2(way.Y, way.X) * 180 / Math.PI - _body.YawDeg)) / TurnDegPerS, least = double.PositiveInfinity;
                var turned = here + set * turn;
                way = goal - turned;
                length = Flat(way);
                // On its way it heads into the current as far as it has to. What is left of its speed brings it on.
                double across = length < 1 ? 0 : (way.X * set.Y - way.Y * set.X) / length, along = length < 1 ? 0 : (way.X * set.X + way.Y * set.Y) / length;
                double makes = Math.Abs(across) >= speed ? 0 : Math.Sqrt(speed * speed - across * across) + along;
                if (length >= 1 && makes < 0.3) return double.NegativeInfinity; // It cannot get there against this current.
                for (double t = 0; t <= EvadeHorizonS; t += 1)
                {
                    var at = t < turn ? here + set * t : length < 1 ? turned : turned + way * Math.Clamp((t - turn) * makes / length, 0, 1);
                    foreach (var o in boats) least = Math.Min(least, Flat(o.P + o.V * t - at) - o.R);
                }
                return least;
            }
            bool Free(Vec3 q) => HasWater(q) && Math.Abs(q.X) < _config.AreaHalfM && Math.Abs(q.Y) < _config.AreaHalfM &&
                !_config.Chart.Any(c => c.TopZ > -1 && Math.Sqrt(Math.Pow(c.X - q.X, 2) + Math.Pow(c.Y - q.Y, 2)) < c.RadiusM + _ability.RadiusM + 3.5) &&
                !_echoes.Any(e => e.Hits > 5 && Now - e.Last < 30 && Flat(e.V) < 0.4 && Flat(e.P - q) < e.R + _ability.RadiusM + 3.5);
            bool lost = evading && (!_body.HasLeg || _body.LegName != "FleetEvade"); // Also when a new order from the station took its place.
            double kept = evading && !lost ? Room(_evadeGoal) : double.NegativeInfinity, best = double.NegativeInfinity;
            Vec3 choice = here;
            foreach (double length in (double[])[12, 18, 26])
                for (int k = 0; k < 24; k++)
                {
                    double a = k * Math.PI / 12;
                    var u = new Vec3(Math.Cos(a), Math.Sin(a), 0);
                    if (!Free(here + u * (length / 3)) || !Free(here + u * (length * 2 / 3)) || !Free(here + u * length)) continue;
                    // The planner takes no goal that somebody is at now, even if he will be gone.
                    if (boats.Any(o => Flat(o.P - here - u * length) < o.R + 6.5)) continue;
                    // More than 20 m is no better, and then the shorter way is.
                    double value = Math.Min(20, Room(here + u * length)) - 0.03 * length;
                    if (value > best + 1e-9) (best, choice) = (value, here + u * length);
                }
            if (double.IsFinite(best) && (!evading || lost || (kept < 6 && best > kept + 2)))
            {
                if (!evading && _work is null) _post ??= here;
                if (!evading) { Evasions++; Note($"moves aside for {worst}: {soonest:F0} s to the closest point"); }
                (_evading, _evadeSince, _evadeGoal) = (worst, Now, choice);
                _legSpeed = null;
                // A hull in waves is a little above or below the water line. Its way is flat all the same: nobody can order it to a height.
                _body.Escape(_ability.ControlsHeight ? choice : choice with { Z = 0 }, _ability.CruiseMps);
            }
            else if (!evading) return false; // No free place around: the planner and the stop rules do what they can.
        }
        else if (evading && worst is null && !_body.HasLeg && !_evadeRests) { _evadeRests = true; Rest(here: true); } // Without an order it would drift.
        if (worst is not null) _evadeRests = false;
        if (worst is not null || near) { _evadeQuiet = -1; return true; }
        if (_evadeQuiet < 0) _evadeQuiet = Now;
        if (Now - _evadeQuiet < 3) return true;
        // The way is free again: the step begins anew from here.
        (_evadeSince, _evadeQuiet, _stepBegun, _evadeRests) = (-1, -1, false, false);
        Note($"clear of {_evading}");
        if (_work is null) Rest();
        return false;
    }

    // ---- What the twin foresees ----

    private double _pace = 1;
    /// <summary>The closest meeting on the way ahead, as the twin forecasts it, and the share of the speed at which it would pass well.</summary>
    public (string Id, double InS, double DistanceM, double Pace)? Foreseen { get; private set; }
    public int PaceChanges { get; private set; }

    /// <summary>
    /// The twin runs the rest of the route ahead with the speed that the vehicle really makes, against the courses that the boats around it tell, and tries the
    /// same way more slowly. The result is recorded in each mode that computes. It changes the speed only in the predictive one.
    /// </summary>
    private void Foresee()
    {
        if (!TwinComputes || _ability.PoweredLift || Rolls || !Every("foresee", 1)) return;
        var route = _body.RemainingRoute;
        if (!_body.HasEstimate || !_body.HasLeg || route.Count == 0 || _body.Position.Z < -3 || route[0].Z < -3) { Foreseen = null; SetPace(1); return; }
        double cruise = Math.Min(Energy.MeasuredSpeedMps, _legSpeed ?? double.PositiveInfinity);
        var boats = _peers.Where(q => Now - q.Value.Track.AtSeconds < 15 && q.Value.Track.Medium != "air" && q.Value.Track.Position.Z > -3 &&
            (q.Key.StartsWith("contact:", StringComparison.Ordinal) || OwnTrack is null || FleetSeparation.MustGiveWay(OwnTrack, q.Value.Track))).Select(q => (Id: q.Key, q.Value.Track)).ToArray();
        (string Id, double InS, double DistanceM) Closest(double speed)
        {
            var (at, leg, best) = (_body.Position, 0, (Id: "", InS: 0.0, DistanceM: double.PositiveInfinity));
            for (int t = 0; t <= FleetForesightS; t++)
            {
                foreach (var (id, track) in boats)
                {
                    double d = Flat(track.At(Now + t) - at) - track.RadiusM - _ability.RadiusM - Math.Min(3, track.PositionStdM);
                    if (d < best.DistanceM) best = (id, t, d);
                }
                for (double left = speed; left > 0 && leg < route.Count;)
                {
                    var way = route[leg] - at;
                    double length = Flat(way);
                    if (length <= left) { left -= length; at = route[leg++]; continue; }
                    at += way * (left / length);
                    left = 0;
                }
            }
            return best;
        }
        const double well = 8;
        var ahead = Closest(cruise);
        if (ahead.DistanceM >= well + (_pace < 1 ? 3 : 0)) { Foreseen = null; SetPace(1); return; }
        double pace = 1, distance = ahead.DistanceM;
        foreach (double p in (double[])[0.7, 0.45])
            if (Closest(cruise * p).DistanceM is var d && Math.Min(d, well) > Math.Min(distance, well) + 1) (pace, distance) = (p, d);
        Foreseen = (ahead.Id, ahead.InS, Math.Round(ahead.DistanceM, 1), pace);
        if (_pace != pace && TwinActs) Note($"twin: {ahead.Id} in {ahead.InS:F0} s at {ahead.DistanceM:F0} m, goes on with {pace * 100:F0} % of the speed: {distance:F0} m");
        SetPace(pace);
    }

    private const int FleetForesightS = 60;

    private void SetPace(double pace)
    {
        if (!TwinActs || pace == _pace) return;
        if (pace < 1) PaceChanges++;
        _pace = pace;
        _body.SpeedLimitMps = pace < 1 ? pace * Energy.MeasuredSpeedMps : null;
    }

    private static double Norm(double deg) { deg %= 360; return deg > 180 ? deg - 360 : deg <= -180 ? deg + 360 : deg; }

    /// <summary>All returns of one sensor from one place within two seconds.</summary>
    private sealed class Look { public string Sensor = ""; public double From, Score, RangeM, HeightM, ViewDeg; public int Count; public Vec3 Sum; public string? Label; public Vec3 At => Sum * (1.0 / Count); }

    private const double LookS = 2.1;
    private (string? Task, double From, int Frames, bool Hit) _blank;
    /// <summary>Assumed share of the error that all returns of one look have in common: the light, the wave, the angle. Only the rest averages out.</summary>
    private const double CommonErrorShare = 0.3;

    private void Observe(FleetReturnV1 r, Vec3 position, (Vec3 Position, double Yaw) pose, double at)
    {
        if (r.Sensor == "aerial-camera") position = position with { Z = 0 };
        if (r.Label is { } label && label != "unclear") _names.Add((position, label));
        var look = _looks.Find(l => l.Sensor == r.Sensor && at - l.From < LookS && Flat(l.At - position) < 6 + 0.05 * r.RangeM);
        if (look is null) _looks.Add(look = new() { Sensor = r.Sensor, From = at });
        look.Count++;
        look.Sum += position;
        (look.Score, look.RangeM, look.HeightM) = (look.Score + r.Score, look.RangeM + r.RangeM, look.HeightM + pose.Position.Z - (_relief is null ? 0 : Math.Max(0, ChartZ(position.X, position.Y))));
        (look.ViewDeg, look.Label) = (Norm(pose.Yaw + r.BearingDeg + 180), r.Label ?? look.Label);
    }

    private void CloseLooks()
    {
        foreach (var l in _looks.Where(l => Now - l.From >= LookS).ToArray())
        {
            _looks.Remove(l);
            if (_relief is not null) { Saw(l); continue; }
            double n = l.Count, range = l.RangeM / n, std = Math.Sqrt(Math.Pow(_body.PositionStdM, 2) + Math.Pow(0.4 + 0.02 * range, 2));
            double ratio = LogRatio(l.Sensor, l.Score / n, range, l.HeightM / n) / (CommonErrorShare + (1 - CommonErrorShare) / n);
            Share(new($"{_config.VehicleId}:{l.Sensor}:{++_messageNumber}", _config.VehicleId, l.Sensor, l.Sensor, Math.Round(l.From, 2), "map",
                new(Math.Round(l.At.X, 1), Math.Round(l.At.Y, 1), Math.Round(l.At.Z, 1)), Math.Round(std, 2), Math.Round(ratio, 3), "geometric-model/own-estimate", Math.Round(l.From + 1800), Math.Round(l.ViewDeg), Math.Round(range, 1), l.Label) { Hits = l.Count });
        }
    }

    private void Share(SharedObservation o)
    {
        var (track, reason) = _knowledge.Add(o, Now);
        if (reason != "ADDED" || track is null) return;
        if (track.EvidenceCount == 1) Note($"found {track.Id} at ({o.Position.X:F0},{o.Position.Y:F0}) with {o.SensorKind}");
        if (_independent) return;
        // Under water each word is dear.
        if (Every($"share:{track.Id}:{o.SensorKind}", LinksNow is ["acoustic"] ? 6 : 0.45)) Send("BROADCAST", o, MessagePriority.Normal, LinksNow.Length > 0 ? LinksNow[0] : null, o.ObservationId);
    }

    // ---- Obstacles and other vehicles ----

    private void Track(FleetReturnV1 r, (Vec3 Position, double Yaw) pose, double at)
    {
        double radius = Math.Max(0.15, r.WidthM / 2), b = (pose.Yaw + r.BearingDeg) * Math.PI / 180, d = r.RangeM + radius;
        var p = pose.Position + new Vec3(Math.Cos(b) * d, Math.Sin(b) * d, 0);
        // What stood still while it was watched has not wandered off since. Only the place of the vehicle has become another by its error.
        foreach (var x in _echoes) if (at - x.Last > 2 && IsFixed(x)) x.V = Vec3.Zero;
        double Gap(Echo x) => at - x.Last is var gap && gap > 2 && IsFixed(x) ? 2 : Math.Max(0, gap);
        var e = _echoes.Where(x => Math.Abs(x.R - radius) < 1 + 0.3 * radius).Select(x => (E: x, D: Flat(x.P + x.V * (at - x.Last) - p))).Where(x => x.D < 2.5 + 0.3 * radius + 1.5 * Gap(x.E)).OrderBy(x => x.D).Select(x => x.E).FirstOrDefault();
        if (e is null)
        {
            _echoes.Add(e = new() { Id = $"{_config.VehicleId}-echo-{++_echoNumber}", P = p, R = radius, Last = at, First = at, Hits = 1, Sensor = r.Sensor });
            return;
        }
        double dt = at - e.Last;
        if (dt <= 0) return;
        var predicted = e.P + e.V * dt;
        var miss = p - predicted;
        double alpha = Math.Max(0.35, 1.0 / (e.Hits + 1)), beta = Math.Max(0.06, 0.6 / (e.Hits + 1));
        (e.P, e.R, e.Last, e.Hits) = (predicted + miss * alpha, e.R + 0.2 * (radius - e.R), at, e.Hits + 1);
        e.StdM = _body.PositionStdM;
        e.V += miss * (beta / Math.Max(0.05, dt));
        if (e.V.Length > 12) e.V *= 12 / e.V.Length;
        e.Explained = Explain(e);
        if (e.Hits < 3) return;
        if (e.Explained is { } name)
        {
            if (Array.Find(_config.Chart, c => c.Id == name) is { } rock) Compare(e, p, rock, pose, at);
            return;
        }
        // The first seconds give no speed worth the name.
        var v = at - e.First > 3 && e.V.Length > 0.45 ? e.V : Vec3.Zero;
        bool moving = v.Length > 0;
        if (e.Hits == 3) Note($"sees an uncharted obstacle at ({e.P.X:F0},{e.P.Y:F0}), radius {e.R:F1} m, with {e.Sensor}");
        if (Every("obstacle:" + e.Id, 0.4)) Tell(e.Id, e.P, e.R, 0.4, v, moving ? 6 : at - e.First > 5 ? 40 : 6, true);
        foreach (string id in _told.Keys.Where(k => k.StartsWith("warned:", StringComparison.Ordinal) && Flat(_told[k].At - e.P) < e.R + 4).ToArray()) Forget(id); // The own look is better than the warning.
        if (_peerAssistance && !moving && at - e.First > 6 && !_ability.PoweredLift && _body.PositionStdM < AidStdM) Warn(e, at);
        // Boats are shared: a submerged peer cannot see them before it comes up.
        if (moving && !Rolls && at - e.First > 4 && Every("boat:" + e.Id, 4))
        {
            var t = new VehicleTrack($"contact:{e.Id}", Math.Round(at, 1), new(Math.Round(e.P.X, 1), Math.Round(e.P.Y, 1), 0), new(Math.Round(v.X, 2), Math.Round(v.Y, 2), 0), Math.Round(e.R, 1), 1.5, 1, 3, "surface", "contact", []);
            Send("BROADCAST", t, MessagePriority.Normal);
            if (LinksNow.Length > 1 && _peers.Any(q => q.Value.Track.Medium == "water" && Flat(q.Value.Track.Position - e.P) < 150)) Send("BROADCAST", t, MessagePriority.Normal, "acoustic");
        }
    }

    /// <summary>
    /// A charted rock in the sonar tells a submerged vehicle where it is. The chart is as good as the echo only when both say the same place,
    /// so until they do the rock is also kept where the own look has it.
    /// </summary>
    private void Compare(Echo e, Vec3 p, FleetChartObjectV1 rock, (Vec3 Position, double Yaw) pose, double at)
    {
        var off = new Vec3(rock.X - p.X, rock.Y - p.Y, 0);
        if (off.Length + e.R > rock.RadiusM + 1 && Every("displaced:" + e.Id, 0.4)) Tell(e.Id, e.P, e.R, 0.4, Vec3.Zero, 6, true);
        if (!Submerged || e.Hits < 5 || Flat(e.P - p) > 1.5 || pose.Position.Z > rock.TopZ || pose.Position.Z < rock.BottomZ) return;
        // Two bodies of this size cannot stand so near each other. So it is this rock, unless a second one on the chart fits as well.
        bool Fits(FleetChartObjectV1 c) => Math.Abs(c.RadiusM - e.R) < 0.5 + 0.25 * c.RadiusM && Math.Sqrt(Math.Pow(c.X - e.P.X, 2) + Math.Pow(c.Y - e.P.Y, 2)) < 0.8 * (c.RadiusM + e.R);
        if (_config.Chart.Count(Fits) != 1 || !Fits(rock) || !Every("chart-fix", 8)) return;
        var place = pose.Position + off;
        var result = _body.Fix(new(_body.NowUtc.AddSeconds(at - Now), place.X, place.Y, ChartFixStdM, "chart:" + rock.Id));
        if (result.InnovationM > 1.5 || !result.Accepted) Note($"position by {rock.Id} on the chart: {(result.Accepted ? "accepted" : result.Reason)} innovation {result.InnovationM:F1} m, std {result.StdBeforeM:F1} to {result.StdAfterM:F1} m");
    }

    /// <summary>What the sonar model declares for range, bearing and width at 20 m, with 1.5 degrees of compass error.</summary>
    private const double ChartFixStdM = 1.2;

    // ---- Places that are free again ----
    // An obstacle that nobody sees any more stays on the map of the planner as unknown ground, and that is right. It goes when a fresh look finds the place empty.

    private sealed class Told { public Vec3 At, Later; public double R, When; public int Empty; }
    private readonly Dictionary<string, Told> _told = [];

    private void Tell(string id, Vec3 at, double radiusM, double uncertaintyM, Vec3 velocity, double lifeS, bool own)
    {
        _told[id] = new() { At = at, Later = at + velocity * 5, R = radiusM, When = Now };
        _body.SeeObstacle(id, at, radiusM, uncertaintyM, velocity, lifeS, own);
    }

    private void Forget(string id)
    {
        if (!_told.Remove(id)) return;
        _body.FreeObstacle(id);
        _echoes.RemoveAll(e => e.Id == id && (IsFixed(e) || Flat(e.V) >= 0.4) && Now - e.Last > 2);
    }

    private void SeeFreePlaces(FleetReturnV1[] returns, string[] swept, (Vec3 Position, double Yaw) pose)
    {
        foreach (var (sensor, range, halfFov) in ((string, double, double)[])[("lidar", 17, 110), ("sonar", 15, 55)]) // About half the range, so that haze or noise does not make a place look empty.
        {
            if (!swept.Contains(sensor)) continue;
            foreach (var (id, t) in _told.ToArray())
            {
                if (Now - t.When < 2) continue;
                bool Empty(Vec3 place)
                {
                    double dx = place.X - pose.Position.X, dy = place.Y - pose.Position.Y, d = Math.Sqrt(dx * dx + dy * dy), half = d > t.R + 1 ? Math.Asin((t.R + 1) / d) * 180 / Math.PI : 90;
                    double bearing = Norm(Math.Atan2(dy, dx) * 180 / Math.PI - pose.Yaw);
                    if (d - t.R > range || Math.Abs(bearing) + Math.Min(half, 40) > halfFov) return false;
                    // Whatever returns from there, or from in front of it, leaves the question open.
                    return !returns.Any(r => r.Sensor == sensor && r.Kind == "obstacle" && r.RangeM < d + t.R + 3 && Math.Abs(Norm(r.BearingDeg - bearing)) < half + Math.Atan2(r.WidthM / 2, Math.Max(0.5, r.RangeM)) * 180 / Math.PI + 2);
                }
                // Something that drifts is looked for where it must be by now.
                bool gone = _echoes.Find(e => e.Id == id) is { } moving && DriftsOn(moving) ? Empty(moving.P + moving.V * (Now - moving.Last)) : Empty(t.At) && Empty(t.Later);
                t.Empty = gone ? t.Empty + 1 : 0;
                if (t.Empty >= 4) Forget(id);
            }
        }
    }

    private string? Explain(Echo e)
    {
        foreach (var c in _config.Chart)
            if (Math.Sqrt(Math.Pow(c.X - e.P.X, 2) + Math.Pow(c.Y - e.P.Y, 2)) < Math.Max(1.5, c.RadiusM) + _body.PositionStdM + 1) return c.Id;
        foreach (var (id, p) in _peers)
            if (!id.StartsWith("contact:", StringComparison.Ordinal) && Now - p.HeardS < 15 && Flat(p.Track.At(Now) - e.P) < 4 + p.Track.PositionStdM + _body.PositionStdM) return id;
        return null;
    }

    /// <summary>It moved steadily when it was last seen, not long ago, and nobody has found its place empty since.</summary>
    private bool DriftsOn(Echo e) => Now - e.Last < DriftMemoryS && Drifted(e);
    /// <summary>
    /// Only water carries things on. On land a vehicle that drives along a slide or a wall sees one piece after the other, which looks like one thing that comes with it.
    /// Such echoes once went on for 45 s at 9 m/s, and one of them lay in the way on a bridge half a kilometre farther on.
    /// </summary>
    private bool Drifted(Echo e) => !Rolls && e.Hits >= SeenOften && e.Last - e.First > 3 && Flat(e.V) >= 0.4;
    private const double DriftMemoryS = 45;

    private static bool IsFixed(Echo e) => e.Hits >= SeenOften && e.Last - e.First > SeenLongS && e.V.Length < 0.45;

    private void RefreshObstacles()
    {
        if (!_body.HasEstimate || !Every("obstacles", 1)) return;
        double z = _body.Position.Z, lowest = z, highest = z;
        foreach (var p in _body.RemainingRoute.Take(2)) (lowest, highest) = (Math.Min(lowest, p.Z), Math.Max(highest, p.Z));
        double margin = _ability.HalfHeightM + (_ability.PoweredLift ? 4 : 1.0);
        foreach (var c in _config.Chart) _body.SetObstacle(c.Id, c.Kind, c.X, c.Y, c.RadiusM + 0.3, c.TopZ > lowest - margin && c.BottomZ < highest + margin);
        _echoes.RemoveAll(e => Now - e.Last > (IsFixed(e) ? RememberS : 60));
        // Seen, its place counts from the vehicle and is exact. Remembered, it is as uncertain as the place of the vehicle was then and is now.
        foreach (var e in _echoes)
            if (e.Explained is null && IsFixed(e) && Now - e.Last > 2 && _told.ContainsKey(e.Id) && Every("remembered:" + e.Id, 2))
                _body.SeeObstacle(e.Id, e.P, e.R, 0.4 + Math.Min(3, Math.Sqrt(e.StdM * e.StdM + _body.PositionStdM * _body.PositionStdM) * (1 - Math.Exp(-(Now - e.Last) / 40))), Vec3.Zero, 40, true);
        foreach (var e in _echoes)
            if (e.Explained is null && Now - e.Last > 2 && DriftsOn(e) && _told.ContainsKey(e.Id))
                _body.SeeObstacle(e.Id, e.P + e.V * (Now - e.Last), e.R, 0.5 + 0.06 * (Now - e.Last), e.V, 4, true);
        // After that nobody knows where the river has it. It is certainly not where it was.
        foreach (var e in _echoes.Where(e => e.Explained is null && Now - e.Last >= DriftMemoryS && Drifted(e) && _told.ContainsKey(e.Id)).ToArray()) Forget(e.Id);
        // Peers on the same level are obstacles that move as they told. The one that gives way keeps a wider berth.
        if (OwnTrack is not { } own) return;
        foreach (var (id, peer) in _peers)
        {
            double age = Now - peer.Track.AtSeconds;
            if (age > 25) continue;
            var p = peer.Track.At(Now);
            if (id == Partner || Math.Abs(p.Z - z) > peer.Track.HalfHeightM + margin + 1 || Flat(p - _body.Position) > 120)
            {
                // It says itself that it is somewhere else, so the place where it was is free of it.
                Forget("peer:" + id);
                continue;
            }
            bool yields = FleetSeparation.MustGiveWay(own, peer.Track);
            Tell("peer:" + id, p, peer.Track.RadiusM, peer.Track.PositionStdM + (yields ? 2.5 : 1) + 0.05 * age, peer.Track.Velocity, 4, false);
        }
        foreach (var (id, peer) in _peers)
        {
            if (id == Partner) continue;
            if (FleetSeparation.Check(own, peer.Track, Now, _ability.PoweredLift ? 6 : 3, _ability.PoweredLift ? 5 : 2) is not { } conflict) continue;
            Conflicts++;
            if (Every("conflict:" + id, 20)) Note($"conflict with {id} in {conflict.InSeconds:F0} s at {conflict.HorizontalM:F0} m, {(conflict.GiveWay ? "gives way" : "keeps its way")}");
        }
    }

    public long Conflicts { get; private set; }

    // ---- Decisions of the vehicle itself ----

    private string? _emergency;
    private const double PlaceLostS = 20;
    private double _placeLostAt = -1;
    public string? Emergency => _emergency;
    public double ReserveWh => _ability.ReserveShare * _body.InitialWh;

    private double PlanningReserve(double returnWh) => !_advanced ? ReserveWh :
        ReserveWh + ReliefPolicy.BufferWh(returnWh, RatesAct ? Energy.MeasuredMovingW : Energy.NominalMovingW);

    public EnergyForecast ReturnForecast(bool measured)
    {
        // Climb down and settle, or come up.
        return Energy.Way(WayHome(_body.Position), 30 + Math.Abs(_body.Position.Z) / Math.Max(0.1, _ability.VerticalMps), measured);
    }

    /// <summary>After the return the vehicle still waits for the others with its computer and its radio on. That comes out of the same battery.</summary>
    private const double WaitAtHomeS = 300;
    private double WaitAtHomeWh => WaitAtHomeS * Energy.IdleW / 3600;

    /// <summary>What must be left to be home with the reserve: by the measured power in the direction of the way home, with its uncertainty, and with the wait there.</summary>
    public EnergyForecast SafeReturn()
    {
        var (dx, dy) = (_config.Home.X - _body.Position.X, _config.Home.Y - _body.Position.Y);
        var f = Energy.Cautious(WayHome(_body.Position), dx, dy, AtHome ? 0 : 30 + Math.Abs(_body.Position.Z) / Math.Max(0.1, _ability.VerticalMps));
        return f with { EnergyWh = f.EnergyWh + (AtHome ? 0 : WaitAtHomeWh) };
    }

    private readonly Queue<(double At, double Left, double Drawn)> _drain = new();

    /// <summary>
    /// What a battery loses in a second beyond what the drives and computers take. It is failing then, and nobody knows when that ends: the whole way home is
    /// reckoned with the loss that is measured now.
    /// </summary>
    private double LossWhPerS()
    {
        if (_drain.Count == 0 || Now - _drain.Last().At >= 1) _drain.Enqueue((Now, _body.RemainingWh, _body.DrawnWh));
        while (_drain.Count > 0 && Now - _drain.Peek().At > 6) _drain.Dequeue();
        if (_drain.Count == 0 || _drain.Peek() is var a && Now - a.At < 3) return 0;
        // It fails when it loses in the older and in the newer half of these seconds. A meter that corrects itself once does so in one of them.
        var mid = _drain.LastOrDefault(q => Now - q.At >= (Now - a.At) / 2 - 1e-6);
        static double Rate((double At, double Left, double Drawn) from, (double At, double Left, double Drawn) to) => (from.Left - to.Left - (to.Drawn - from.Drawn)) / Math.Max(0.5, to.At - from.At);
        double lost = Math.Min(Rate(a, mid), Rate(mid, (Now, _body.RemainingWh, _body.DrawnWh)));
        return lost < 0.02 ? 0 : lost;
    }

    private void Guard()
    {
        if (!_body.HasEstimate) return;
        // On a deck it does not lose energy, and on the last meters above one the deck is the nearest safe place.
        if (_docking is { } dock && (dock.OnDeck || dock.Phase == "Descend")) return;
        var back = SafeReturn();
        bool home = _recalled && (_work is null || _work.Kind is "return" or "recover");
        if (_emergency is null && !home && !AtHome && _body.RemainingWh - back.EnergyWh < PlanningReserve(back.EnergyWh) + LossWhPerS() * back.Seconds)
        {
            _emergency = "ENERGY_RETURN";
            Note($"returns on its own: {_body.RemainingWh:F1} Wh left, the way back takes {back.EnergyWh:F1} Wh, reserve {ReserveWh:F1} Wh" + (LossWhPerS() is > 0 and var loss ? $", the battery loses {loss * 60:F1} Wh a minute" : ""));
            EndWork("Failed", "ENERGY_RETURN");
            GoHome();
            return;
        }
        // Under water nothing but its own log tells a vehicle where it is. When that has lost the ground, no leg can be followed any more; satellites are at the surface.
        if (!Submerged || _body.KnowsPlace) _placeLostAt = -1;
        else if (_placeLostAt < 0) _placeLostAt = Now;
        else if (Now - _placeLostAt > PlaceLostS && !_surfacing && _work?.Id != "local:find-place")
        {
            Note($"does not know its place for {PlaceLostS} s: comes up to find it");
            EndWork("Failed", "POSITION_LOST");
            Local("find-place", () =>
            {
                _steps.Add(SurfaceClear());
                _steps.Add(Height("SurfaceForPlace", () => -0.12, 240));
                _steps.Add(new("FindPlace", () => { }, () => _body.KnowsPlace, 180) { NeedsLeg = false });
                _steps.Add(new("PlaceFound", () => { if (_recalled || _emergency is not null) GoHome(); else EndWork("Completed", "PLACE_FOUND"); }, () => true));
            });
            return;
        }
        // Without any contact a submerged vehicle comes up, where the radio works.
        double silent = Now - _heard.Where(h => !h.Key.StartsWith("contact:", StringComparison.Ordinal)).Select(h => h.Value.At).DefaultIfEmpty(_started).Max();
        if (Submerged && silent > 150 && !(ActsUnderAuthority && (_work is not null || _next is not null)) && !_surfacing && _work?.Kind != "recover" && _emergency is null)
        {
            _surfacing = true;
            Note($"no contact for {silent:F0} s: comes up to reconnect");
            EndWork("Failed", "LINK_LOST");
            Local("surface-reconnect", () =>
            {
                _steps.Add(SurfaceClear());
                _steps.Add(Height("SurfaceToReconnect", () => -0.12, 240));
            });
        }
        else if (_surfacing && silent < 5 && (!Submerged || _work is not { Id: "local:surface-reconnect" })) // Also when an order reached it on the way up.
        {
            _surfacing = false;
            Note("contact is back");
        }
        // Lost link above the water without a task: go where the station can hear it.
        if (!Submerged && _work is null && !_recalled && silent > 120 && !AtHome) { Note($"no contact for {silent:F0} s without a task: returns"); _recalled = true; GoHome(); }
    }

    private bool AtHome => Math.Sqrt(Math.Pow(_body.Position.X - _config.Home.X, 2) + Math.Pow(_body.Position.Y - _config.Home.Y, 2)) < 8 && (!_ability.PoweredLift || Up < 1.5);

    private void Local(string id, Action plan)
    {
        _work = new() { Id = $"local:{id}", Kind = "local", Revision = 0, AcceptedS = Now, LastReportS = Now, Target = _body.Position };
        _steps.Clear();
        (_stepBegun, _stepDone) = (false, 0);
        plan();
    }

    private void GoHome() => Local("return", () => { if (_relief is not null) PlanWayHome(); else PlanReturn(new(_config.Home.X, _config.Home.Y, _config.Home.Z)); });

    private static double Flat(Vec3 v) => Math.Sqrt(v.X * v.X + v.Y * v.Y);
}
