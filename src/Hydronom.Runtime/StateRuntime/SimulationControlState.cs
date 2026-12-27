using Hydronom.Core.Domain;
using Hydronom.Core.Simulation.Truth;
using Hydronom.Core.State.Authority;
using Hydronom.Core.Time;

namespace Hydronom.Runtime.StateRuntime;

/// <summary>
/// Immutable committed state of the simulation control loop. Sample time is distinct
/// from publication time. A revision belongs to this runtime instance only.
/// </summary>
public readonly record struct SimulationControlSnapshot(
    string VehicleId, VehicleState State, VehicleStateSourceKind Source,
    DateTime? SampleUtc, long Revision)
{
    public const string FrameId = "map";

    // Only an actual physical-model step provides simulation truth.
    public bool TryCreatePhysicsTruth(out PhysicsTruthState truth)
    {
        truth = default;
        if (Source != VehicleStateSourceKind.PhysicsTruth || SampleUtc is not { } time ||
            time == default || time.Kind != DateTimeKind.Utc || !State.IsFinite)
            return false;

        truth = new PhysicsTruthState(
            VehicleId, time, State.Position, State.LinearVelocity, Vec3.Zero,
            State.Orientation, State.AngularVelocity, Vec3.Zero,
            new PhysicsLoads(State.LinearForce, State.AngularTorque),
            "SIM_CONTROL_STATE", FrameId, $"sim-control-{Revision}");
        return true;
    }
}

/// <summary>
/// Single writer owned by the simulation loop. Estimated sensor state stays in
/// VehicleStateStore; it cannot mutate this simulation state implicitly.
/// </summary>
public sealed class SimulationControlState
{
    private readonly bool _allowExternalPose;
    private readonly ITimeSource _timeSource;
    private DateTime? _lastExternalUtc;

    public SimulationControlState(string vehicleId, bool allowExternalPose, ITimeSource? timeSource = null)
    {
        if (string.IsNullOrWhiteSpace(vehicleId) ||
            string.Equals(vehicleId.Trim(), "UNKNOWN", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("A runtime vehicle id is required.", nameof(vehicleId));

        _allowExternalPose = allowExternalPose;
        _timeSource = timeSource ?? SystemTimeSource.Shared;
        Current = new SimulationControlSnapshot(vehicleId.Trim(), VehicleState.Zero,
            VehicleStateSourceKind.Unknown, null, 0);
    }

    public ITimeSource TimeSource => _timeSource;

    public SimulationControlSnapshot Current { get; private set; }

    public bool IsCurrentExternalObservation(DateTime sampleUtc) =>
        Current.Source == VehicleStateSourceKind.ExternalPose && Current.SampleUtc == sampleUtc;

    public bool TryCommitExternal(VehicleState candidate, DateTime sampleUtc, DateTime nowUtc, TimeSpan freshness)
    {
        if (!_allowExternalPose || !candidate.IsFinite ||
            !IsUtc(sampleUtc) || !IsUtc(nowUtc) || sampleUtc > nowUtc ||
            freshness <= TimeSpan.Zero || nowUtc - sampleUtc > freshness ||
            (_lastExternalUtc is { } previous && sampleUtc <= previous))
            return false;

        Commit(candidate, VehicleStateSourceKind.ExternalPose, sampleUtc);
        _lastExternalUtc = sampleUtc;
        return true;
    }

    public bool TryCommitExternal(VehicleState candidate, DateTime sampleUtc, TimeSpan freshness) =>
        TryCommitExternal(candidate, sampleUtc, _timeSource.UtcNow, freshness);

    public void CommitSynthetic(VehicleState candidate) =>
        CommitSynthetic(candidate, _timeSource.UtcNow);

    public void CommitSynthetic(VehicleState candidate, DateTime nowUtc)
    {
        if (!candidate.IsFinite || !IsUtc(nowUtc) ||
            (Current.SampleUtc is { } previous && nowUtc <= previous))
            throw new InvalidOperationException("Invalid simulation integration result or clock.");

        Commit(candidate, VehicleStateSourceKind.PhysicsTruth, nowUtc);
    }

    private void Commit(VehicleState candidate, VehicleStateSourceKind source, DateTime sampleUtc)
    {
        Current = new SimulationControlSnapshot(Current.VehicleId, candidate, source,
            sampleUtc, checked(Current.Revision + 1));
    }

    private static bool IsUtc(DateTime time) => time != default && time.Kind == DateTimeKind.Utc;
}
