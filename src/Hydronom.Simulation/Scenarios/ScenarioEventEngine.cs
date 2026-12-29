using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Simulation.Environment;
using Hydronom.Simulation.Sensors;

namespace Hydronom.Simulation.Scenarios;

public enum ScenarioEventKind
{
    WindRamp = 0,
    WindGust = 1,
    CurrentRamp = 2,
    WaveStateChange = 3,
    VisibilityChange = 4,
    MovingObstacleSpawn = 5,
    SensorFault = 6
}

public enum ScenarioEventStatus
{
    Scheduled = 0,
    Active = 1,
    Completed = 2
}

/// <summary>
/// Read-only mission context passed into <see cref="ScenarioEventEngine"/> to evaluate mission-event triggers
/// without coupling to or modifying Hydronom's autonomy decision layer.
/// </summary>
public readonly record struct ScenarioMissionContext(
    double SimTimeSec,
    Vec3 VehiclePositionWorldM,
    int ActiveWaypointIndex = 0,
    string? MissionPhase = null);

/// <summary>
/// Deterministic scenario event definition supporting both time-window and mission-condition triggers.
/// </summary>
public sealed record ScenarioEventSpec(
    string EventId,
    ScenarioEventKind Kind,
    double StartSimTimeSec,
    double? EndSimTimeSec = null,
    ulong EventSeed = 0,
    Vec3 TargetVectorWorld = default,
    double ScalarValueA = 0.0,
    double ScalarValueB = 0.0,
    double ScalarValueC = 0.0,
    string? TargetSensorId = null,
    SensorFaultKind SensorFaultKind = SensorFaultKind.None,
    MovingEnvironmentObject? MovingObstacle = null,
    Func<ScenarioMissionContext, bool>? MissionCondition = null)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(EventId))
            throw new ArgumentException("EventId is required.", nameof(EventId));
        if (!double.IsFinite(StartSimTimeSec) || StartSimTimeSec < 0.0)
            throw new ArgumentOutOfRangeException(nameof(StartSimTimeSec));
        if (EndSimTimeSec is { } end && (!double.IsFinite(end) || end < StartSimTimeSec))
            throw new ArgumentOutOfRangeException(nameof(EndSimTimeSec));
        if (Kind == ScenarioEventKind.MovingObstacleSpawn && MovingObstacle is null)
            throw new ArgumentException($"MovingObstacleSpawn event '{EventId}' requires MovingObstacle.");
        if (Kind == ScenarioEventKind.SensorFault && (string.IsNullOrWhiteSpace(TargetSensorId) || SensorFaultKind == SensorFaultKind.None))
            throw new ArgumentException($"SensorFault event '{EventId}' requires TargetSensorId and SensorFaultKind.");
        MovingObstacle?.Validate();
    }
}

public sealed record ScenarioEventAuditRecord(
    string EventId,
    ScenarioEventKind Kind,
    ulong EventSeed,
    double StartSimTimeSec,
    double? EndSimTimeSec,
    ScenarioEventStatus Status,
    int AppliedCount,
    double? FirstAppliedSimTimeSec,
    double? LastAppliedSimTimeSec);

public sealed record ScenarioEnvironmentEvaluation(
    double SimTimeSec,
    ulong ScenarioSeed,
    OceanEnvironmentField Ocean,
    DynamicAtmosphereField Atmosphere,
    IReadOnlyList<(MovingEnvironmentObject Spec, Vec3 PositionWorldM, Vec3 VelocityWorldMps)> ActiveMovingObstacles,
    IReadOnlyList<string> ActiveEventIds,
    IReadOnlyList<ScenarioEventAuditRecord> EventAudit);

/// <summary>
/// Deterministic timeline and mission-event driven dynamic scenario engine (P06-P4).
/// Orchestrates smooth wind ramps, discrete gusts, shifting water currents, sea-state transitions,
/// atmospheric visibility changes, moving environmental obstacles, and reuses the existing
/// <see cref="SensorFaultInjector"/> for scheduled sensor dropouts and recovery.
/// </summary>
public sealed class ScenarioEventEngine
{
    private sealed class EventTrack
    {
        public ScenarioEventSpec Spec { get; }
        public ulong ResolvedSeed { get; }
        public bool LatchedTriggered { get; set; }
        public double? TriggeredSimTimeSec { get; set; }
        public int AppliedCount { get; set; }
        public double? FirstAppliedSimTimeSec { get; set; }
        public double? LastAppliedSimTimeSec { get; set; }
        public ScenarioEventStatus Status { get; set; } = ScenarioEventStatus.Scheduled;

        public EventTrack(ScenarioEventSpec spec, ulong resolvedSeed)
        {
            Spec = spec;
            ResolvedSeed = resolvedSeed;
        }
    }

    private readonly ulong _scenarioSeed;
    private readonly Vec3 _baseWindWorldMps;
    private readonly Vec3 _baseCurrentWorldMps;
    private readonly double _baseVisibilityM;
    private readonly double _fluidDensityKgM3;
    private readonly double? _waterDepthM;
    private readonly List<EventTrack> _tracks = new();
    private readonly Dictionary<string, SensorFaultInjector> _sensorInjectors = new(StringComparer.OrdinalIgnoreCase);

    public ScenarioEventEngine(
        ulong scenarioSeed,
        IEnumerable<ScenarioEventSpec> events,
        Vec3 baseWindWorldMps = default,
        Vec3 baseCurrentWorldMps = default,
        double baseVisibilityM = 10_000.0,
        double fluidDensityKgM3 = OceanEnvironmentField.DefaultSeawaterDensityKgM3,
        double? waterDepthM = null)
    {
        ArgumentNullException.ThrowIfNull(events);
        if (!double.IsFinite(baseVisibilityM) || baseVisibilityM <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(baseVisibilityM));

        _scenarioSeed = scenarioSeed;
        _baseWindWorldMps = baseWindWorldMps;
        _baseCurrentWorldMps = baseCurrentWorldMps;
        _baseVisibilityM = baseVisibilityM;
        _fluidDensityKgM3 = fluidDensityKgM3;
        _waterDepthM = waterDepthM;

        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int index = 0;
        foreach (var ev in events)
        {
            ev.Validate();
            if (!seenIds.Add(ev.EventId))
                throw new InvalidOperationException($"Duplicate ScenarioEventId '{ev.EventId}'.");

            ulong resolvedSeed = ev.EventSeed != 0
                ? ev.EventSeed
                : DeriveSeed(scenarioSeed, ev.EventId, index);
            _tracks.Add(new EventTrack(ev, resolvedSeed));
            index++;

            if (ev.Kind == ScenarioEventKind.SensorFault && !string.IsNullOrWhiteSpace(ev.TargetSensorId))
            {
                if (!_sensorInjectors.TryGetValue(ev.TargetSensorId, out var injector))
                {
                    var prof = new SensorDisturbanceProfile(
                        SensorId: ev.TargetSensorId,
                        IsGpsSensor: ev.TargetSensorId.Contains("gps", StringComparison.OrdinalIgnoreCase),
                        ConstantBias: Vec3.Zero,
                        RandomWalkStdDevPerSqrtSec: Vec3.Zero,
                        LatencySec: 0.0,
                        OutlierMagnitude: ev.TargetVectorWorld);
                    injector = new SensorFaultInjector(prof, resolvedSeed);
                    _sensorInjectors[ev.TargetSensorId] = injector;
                }

                double endSec = ev.EndSimTimeSec ?? double.MaxValue;
                injector.AddScheduledFault(new ScheduledSensorFault(
                    ev.TargetSensorId,
                    ev.SensorFaultKind,
                    ev.StartSimTimeSec,
                    endSec,
                    ev.TargetVectorWorld));
            }
        }
    }

    public ulong ScenarioSeed => _scenarioSeed;

    public SensorFaultInjector? GetSensorFaultInjector(string sensorId) =>
        _sensorInjectors.TryGetValue(sensorId, out var inj) ? inj : null;

    /// <summary>
    /// Evaluates the complete dynamic environment (wind, gusts, current, waves, visibility, moving obstacles)
    /// at <paramref name="context"/> and updates deterministic event audit states.
    /// </summary>
    public ScenarioEnvironmentEvaluation Evaluate(ScenarioMissionContext context)
    {
        double t = context.SimTimeSec;
        if (!double.IsFinite(t) || t < 0.0)
            throw new ArgumentOutOfRangeException(nameof(context), "SimTimeSec must be finite and non-negative.");

        Vec3 windWorld = _baseWindWorldMps;
        Vec3 currentWorld = _baseCurrentWorldMps;
        double visibilityM = _baseVisibilityM;
        var gusts = new List<WindGustEvent>();
        var waves = new List<WaveComponent>();
        var movingObstacles = new List<MovingEnvironmentObject>();
        var activeEventIds = new List<string>();

        foreach (var track in _tracks)
        {
            var ev = track.Spec;
            bool conditionMet = ev.MissionCondition is null
                ? t >= ev.StartSimTimeSec - 1e-9
                : (track.LatchedTriggered || (t >= ev.StartSimTimeSec - 1e-9 && ev.MissionCondition(context)));

            if (conditionMet && !track.LatchedTriggered)
            {
                track.LatchedTriggered = true;
                // Time-window events anchor strictly to ev.StartSimTimeSec (independent of sampling cadence);
                // mission-condition events anchor to the simulation time when the condition first latched.
                track.TriggeredSimTimeSec = ev.MissionCondition is null ? ev.StartSimTimeSec : t;
            }

            double effStart = track.TriggeredSimTimeSec ?? ev.StartSimTimeSec;
            bool ended = ev.EndSimTimeSec.HasValue && t > ev.EndSimTimeSec.Value + 1e-9;
            bool active = track.LatchedTriggered && !ended;

            if (active)
            {
                track.Status = ScenarioEventStatus.Active;
                track.AppliedCount++;
                track.FirstAppliedSimTimeSec ??= t;
                track.LastAppliedSimTimeSec = t;
                activeEventIds.Add(ev.EventId);
            }
            else if (track.LatchedTriggered && ended)
            {
                track.Status = ScenarioEventStatus.Completed;
            }
            else
            {
                track.Status = ScenarioEventStatus.Scheduled;
            }

            // Apply persistent ramp / completed-state transitions cleanly
            switch (ev.Kind)
            {
                case ScenarioEventKind.WindRamp:
                    if (track.LatchedTriggered)
                    {
                        double alpha = ComputeRampAlpha(t, effStart, ev.EndSimTimeSec);
                        windWorld += ev.TargetVectorWorld * alpha;
                    }
                    break;

                case ScenarioEventKind.CurrentRamp:
                    if (track.LatchedTriggered)
                    {
                        double alpha = ComputeRampAlpha(t, effStart, ev.EndSimTimeSec);
                        currentWorld += ev.TargetVectorWorld * alpha;
                    }
                    break;

                case ScenarioEventKind.WindGust:
                    if (track.LatchedTriggered)
                    {
                        double dur = Math.Max(0.1, (ev.EndSimTimeSec ?? (effStart + 5.0)) - effStart);
                        gusts.Add(new WindGustEvent(ev.EventId, effStart, dur, ev.TargetVectorWorld));
                    }
                    break;

                case ScenarioEventKind.WaveStateChange:
                    if (active && ev.ScalarValueA > 0.0 && ev.ScalarValueB > 0.0)
                    {
                        var comp = WaveSpectrumFactory.CreateIrregularPiersonMoskowitz(
                            significantWaveHeightM: ev.ScalarValueA,
                            peakPeriodSec: ev.ScalarValueB,
                            meanDirectionRad: ev.ScalarValueC,
                            componentCount: 8,
                            directionalSpreadRad: 0.25,
                            seed: track.ResolvedSeed);
                        waves.AddRange(comp);
                    }
                    break;

                case ScenarioEventKind.VisibilityChange:
                    if (active && ev.ScalarValueA > 0.0)
                    {
                        visibilityM = Math.Min(visibilityM, ev.ScalarValueA);
                    }
                    break;

                case ScenarioEventKind.MovingObstacleSpawn:
                    if (track.LatchedTriggered && ev.MovingObstacle is { } obs)
                    {
                        var shifted = obs with { SpawnTimeSec = effStart, DespawnTimeSec = ev.EndSimTimeSec };
                        if (shifted.IsActiveAt(t))
                            movingObstacles.Add(shifted);
                    }
                    break;

                case ScenarioEventKind.SensorFault:
                    // Managed deterministically by the bound SensorFaultInjector instance.
                    break;
            }
        }

        var ocean = new OceanEnvironmentField(
            fluidDensityKgM3: _fluidDensityKgM3,
            uniformCurrentWorldMps: currentWorld,
            surfaceWindWorldMps: windWorld,
            waveComponents: waves,
            waterDepthM: _waterDepthM,
            movingObjects: movingObstacles);

        var atmosphere = new DynamicAtmosphereField(
            baseWindWorldMps: windWorld,
            meteorologicalVisibilityM: visibilityM,
            gusts: gusts);

        var activeObstacles = ocean.EvaluateActiveMovingObjects(t);
        var audit = _tracks.Select(tr => new ScenarioEventAuditRecord(
            EventId: tr.Spec.EventId,
            Kind: tr.Spec.Kind,
            EventSeed: tr.ResolvedSeed,
            StartSimTimeSec: tr.Spec.StartSimTimeSec,
            EndSimTimeSec: tr.Spec.EndSimTimeSec,
            Status: tr.Status,
            AppliedCount: tr.AppliedCount,
            FirstAppliedSimTimeSec: tr.FirstAppliedSimTimeSec,
            LastAppliedSimTimeSec: tr.LastAppliedSimTimeSec)).ToArray();

        return new ScenarioEnvironmentEvaluation(
            SimTimeSec: t,
            ScenarioSeed: _scenarioSeed,
            Ocean: ocean,
            Atmosphere: atmosphere,
            ActiveMovingObstacles: activeObstacles,
            ActiveEventIds: activeEventIds,
            EventAudit: audit);
    }

    /// <summary>
    /// Evaluates a sensor measurement through the scenario's managed <see cref="SensorFaultInjector"/>.
    /// </summary>
    public SensorFaultInjectionResult EvaluateSensorMeasurement(
        string sensorId,
        Vec3 trueValue,
        DateTime captureUtc,
        double simTimeSec,
        double dtSec,
        double depthBelowSurfaceM = 0.0)
    {
        if (_sensorInjectors.TryGetValue(sensorId, out var injector))
            return injector.Process(trueValue, captureUtc, simTimeSec, dtSec, depthBelowSurfaceM);

        return new SensorFaultInjectionResult(true, trueValue, captureUtc, SensorFaultKind.None, Vec3.Zero);
    }

    /// <summary>
    /// Canonical Package 06 multi-stage scenario timeline:
    /// 0–30 s calm nominal -> 30–60 s rising wind -> 60–90 s shifting current ->
    /// 90 s moving obstacle spawn -> 120–150 s GPS dropout -> 150 s+ sensor recovery.
    /// </summary>
    public static ScenarioEventEngine CreateCanonicalMultiStageScenario(ulong seed = 202606)
    {
        var events = new[]
        {
            new ScenarioEventSpec(
                EventId: "ev_rising_wind_30_60",
                Kind: ScenarioEventKind.WindRamp,
                StartSimTimeSec: 30.0,
                EndSimTimeSec: 60.0,
                TargetVectorWorld: new Vec3(0.0, 8.0, 0.0)),
            new ScenarioEventSpec(
                EventId: "ev_shifting_current_60_90",
                Kind: ScenarioEventKind.CurrentRamp,
                StartSimTimeSec: 60.0,
                EndSimTimeSec: 90.0,
                TargetVectorWorld: new Vec3(0.75, -0.35, 0.0)),
            new ScenarioEventSpec(
                EventId: "ev_moving_obstacle_90",
                Kind: ScenarioEventKind.MovingObstacleSpawn,
                StartSimTimeSec: 90.0,
                EndSimTimeSec: 180.0,
                MovingObstacle: new MovingEnvironmentObject(
                    ObjectId: "drifting_craft_90",
                    Kind: "moving_obstacle",
                    InitialPositionWorldM: new Vec3(25.0, -10.0, 0.0),
                    ConstantVelocityWorldMps: new Vec3(-0.6, 0.4, 0.0),
                    BoundingRadiusM: 1.5,
                    SpawnTimeSec: 90.0,
                    DespawnTimeSec: 180.0)),
            new ScenarioEventSpec(
                EventId: "ev_gps_dropout_120_150",
                Kind: ScenarioEventKind.SensorFault,
                StartSimTimeSec: 120.0,
                EndSimTimeSec: 150.0,
                TargetSensorId: "gps0",
                SensorFaultKind: SensorFaultKind.Dropout)
        };

        return new ScenarioEventEngine(
            scenarioSeed: seed,
            events: events,
            baseWindWorldMps: new Vec3(0.0, 1.0, 0.0),
            baseCurrentWorldMps: Vec3.Zero,
            baseVisibilityM: 10_000.0);
    }

    private static double ComputeRampAlpha(double t, double start, double? end)
    {
        if (!end.HasValue || end.Value <= start + 1e-9)
            return t >= start - 1e-9 ? 1.0 : 0.0;
        return Math.Clamp((t - start) / (end.Value - start), 0.0, 1.0);
    }

    private static ulong DeriveSeed(ulong baseSeed, string eventId, int index)
    {
        const ulong offset = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        ulong h = offset ^ baseSeed ^ (ulong)index;
        foreach (char c in eventId)
        {
            h ^= c;
            h *= prime;
        }
        return h == 0 ? 0x9E3779B97F4A7C15UL : h;
    }
}
