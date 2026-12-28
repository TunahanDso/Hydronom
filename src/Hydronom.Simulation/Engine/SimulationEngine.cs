using System;
using System.Collections.Generic;
using Hydronom.Core.Domain;
using Hydronom.Core.Time;
using Hydronom.Core.Vehicles.Views;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.Dynamics;
using Hydronom.Simulation.Integration;

namespace Hydronom.Simulation.Engine;

public sealed record SimulationStepSnapshot(
    long StepIndex,
    DateTime SimulationUtc,
    double ElapsedSeconds,
    RigidBodyStepReport Report,
    string? ProfileId,
    string? ProfileDigest,
    VehicleState VehicleState);

/// <summary>
/// Deterministic fixed-step simulation engine driven by <see cref="DeterministicSimulationClock"/>.
/// Consumes <see cref="VehicleDigitalTwinView"/> (zero hardware pin information) or explicit
/// <see cref="RigidBody6DofParameters"/> and guarantees bit-for-bit reproducible trajectories.
/// </summary>
public sealed class SimulationEngine
{
    private readonly RigidBody6DofIntegrator _integrator;
    private readonly RigidBody6DofParameters _parameters;
    private readonly IDynamicsModel _dynamicsModel;
    private readonly VehicleDigitalTwinView? _digitalTwin;
    private readonly DeterministicSimulationClock _clock;
    private readonly IntegrationMethod _method;
    private readonly RigidBody6DofState _initialState;
    private readonly DateTime _initialEpochUtc;

    private RigidBody6DofState _currentState;
    private Wrench6Dof _lastAppliedWrench;

    public SimulationEngine(
        RigidBody6DofParameters parameters,
        IDynamicsModel? dynamicsModel = null,
        DeterministicSimulationClock? clock = null,
        RigidBody6DofState? initialState = null,
        IntegrationMethod method = IntegrationMethod.RungeKutta4,
        VehicleDigitalTwinView? digitalTwin = null,
        RigidBody6DofIntegrator? integrator = null)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        parameters.Validate();

        var resolvedInitial = initialState ?? RigidBody6DofState.Zero;
        resolvedInitial.Validate(nameof(initialState));

        _parameters = parameters;
        _dynamicsModel = dynamicsModel ?? ExternalWrenchOnlyDynamicsModel.Instance;
        _clock = clock ?? new DeterministicSimulationClock();
        _method = method;
        _digitalTwin = digitalTwin;
        _integrator = integrator ?? new RigidBody6DofIntegrator();
        _initialState = resolvedInitial;
        _initialEpochUtc = _clock.EpochUtc;
        _currentState = resolvedInitial;
        _lastAppliedWrench = Wrench6Dof.Zero;
    }

    public static SimulationEngine FromDigitalTwin(
        VehicleDigitalTwinView digitalTwin,
        IDynamicsModel? dynamicsModel = null,
        DeterministicSimulationClock? clock = null,
        RigidBody6DofState? initialState = null,
        IntegrationMethod method = IntegrationMethod.RungeKutta4,
        bool includeAddedMass = false,
        bool enforceSpeedCaps = false)
    {
        ArgumentNullException.ThrowIfNull(digitalTwin);

        var parameters = RigidBody6DofParameters.FromDigitalTwinView(
            digitalTwin,
            includeAddedMass: includeAddedMass,
            enforceSpeedCaps: enforceSpeedCaps);

        var resolvedClock = clock ?? new DeterministicSimulationClock(
            fixedStep: TimeSpan.FromSeconds(digitalTwin.Simulation.DefaultTimeStepSeconds));

        return new SimulationEngine(
            parameters: parameters,
            dynamicsModel: dynamicsModel,
            clock: resolvedClock,
            initialState: initialState,
            method: method,
            digitalTwin: digitalTwin);
    }

    public RigidBody6DofParameters Parameters => _parameters;
    public VehicleDigitalTwinView? DigitalTwin => _digitalTwin;
    public DeterministicSimulationClock Clock => _clock;
    public IntegrationMethod Method => _method;
    public RigidBody6DofState CurrentState => _currentState;
    public Wrench6Dof LastAppliedWrench => _lastAppliedWrench;
    public long StepIndex => _clock.StepIndex;
    public double FixedTimeStepSec => _clock.FixedStep.TotalSeconds;

    public RigidBody6DofState StepStateOnly(Wrench6Dof externalControlWrench = default)
    {
        if (_clock.IsPaused)
            throw new InvalidOperationException("Cannot advance SimulationEngine while DeterministicSimulationClock is paused.");

        double dtSec = _clock.FixedStep.TotalSeconds;
        double t0 = _clock.Elapsed.TotalSeconds;
        long nextStepIndex = _clock.StepIndex + 1;

        var (nextState, appliedWrench) = _integrator.StepStateOnly(
            state: _currentState,
            parameters: _parameters,
            dynamicsModel: _dynamicsModel,
            externalControlWrench: externalControlWrench,
            dtSec: dtSec,
            simulationTimeSec: t0,
            stepIndex: nextStepIndex,
            method: _method,
            digitalTwin: _digitalTwin);

        _clock.Step();
        _currentState = nextState;
        _lastAppliedWrench = appliedWrench;
        return nextState;
    }

    public SimulationStepSnapshot Step(Wrench6Dof externalControlWrench = default)
    {
        if (_clock.IsPaused)
            throw new InvalidOperationException("Cannot advance SimulationEngine while DeterministicSimulationClock is paused.");

        double dtSec = _clock.FixedStep.TotalSeconds;
        double t0 = _clock.Elapsed.TotalSeconds;
        long nextStepIndex = _clock.StepIndex + 1;

        var report = _integrator.Step(
            state: _currentState,
            parameters: _parameters,
            dynamicsModel: _dynamicsModel,
            externalControlWrench: externalControlWrench,
            dtSec: dtSec,
            simulationTimeSec: t0,
            stepIndex: nextStepIndex,
            method: _method,
            digitalTwin: _digitalTwin);

        _clock.Step();
        _currentState = report.State;
        _lastAppliedWrench = report.AppliedWrench;

        return new SimulationStepSnapshot(
            StepIndex: _clock.StepIndex,
            SimulationUtc: _clock.UtcNow,
            ElapsedSeconds: _clock.Elapsed.TotalSeconds,
            Report: report,
            ProfileId: _digitalTwin?.ProfileId,
            ProfileDigest: _digitalTwin?.ProfileDigest,
            VehicleState: _currentState.ToVehicleState(_lastAppliedWrench));
    }

    public SimulationStepSnapshot StepMultiple(
        int stepCount,
        Func<long, RigidBody6DofState, Wrench6Dof>? controlProvider = null)
    {
        if (stepCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(stepCount), stepCount, "Step count must be strictly positive.");

        SimulationStepSnapshot? last = null;
        for (int i = 0; i < stepCount; i++)
        {
            var wrench = controlProvider is null
                ? Wrench6Dof.Zero
                : controlProvider(_clock.StepIndex + 1, _currentState);
            last = Step(wrench);
        }

        return last!;
    }

    public IReadOnlyList<SimulationStepSnapshot> RunTrajectory(
        int stepCount,
        Func<long, RigidBody6DofState, Wrench6Dof>? controlProvider = null)
    {
        if (stepCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(stepCount), stepCount, "Step count must be strictly positive.");

        var results = new List<SimulationStepSnapshot>(stepCount);
        for (int i = 0; i < stepCount; i++)
        {
            var wrench = controlProvider is null
                ? Wrench6Dof.Zero
                : controlProvider(_clock.StepIndex + 1, _currentState);
            results.Add(Step(wrench));
        }

        return results;
    }

    public void Reset(RigidBody6DofState? newInitialState = null, DateTime? newEpochUtc = null)
    {
        var resolved = newInitialState ?? _initialState;
        resolved.Validate(nameof(newInitialState));

        _clock.Reset(newEpochUtc ?? _initialEpochUtc);
        _currentState = resolved;
        _lastAppliedWrench = Wrench6Dof.Zero;
    }
}
