using Hydronom.Core.Control;
using Hydronom.Core.Control.Degraded;
using Hydronom.Core.Domain;
using Hydronom.Core.Simulation.Environment;
using Hydronom.Runtime.Actuators;

partial class Program
{
    /// <summary>State of the drives as the vehicle itself knows it, and what its fault control does with them.</summary>
    /// <param name="Shares">Share of its order that each drive gives.</param>
    /// <param name="StuckN">Thrust that a drive gives against its order.</param>
    /// <param name="CanSteer">False when the drives cannot turn the vehicle without pushing it along.</param>
    /// <param name="ClearanceM">Least distance to anything on the way that the fault control has found. Null when it does not drive.</param>
    internal sealed record DriveHealth(double[] Shares, double[] StuckN, bool CanSteer, LevelAuthority Authority, bool Drives, double? ClearanceM);

    internal sealed partial class RuntimeHostEngine
    {
        // A drive that seems to give nothing gets a trial order now and then. Without one nobody would learn that it works again.
        private const double TrialAfterS = 20, TrialAtMostAfterS = 60, TrialS = 2.5, TrialShare = 0.4, TrialFreeM = 40, TrialClearM = 15;
        private readonly SimulatedDrives _simulatedDrives = new();
        private PlanarHull? _planarHull;
        private LevelThruster[] _levelThrusters = [];
        private ActuatorHealthEstimator? _driveEstimate;
        private DegradedMotionPlanner? _degradedPlanner;
        private DegradedPlan? _degradedPlan;
        private LevelAuthority? _levelAuthority;
        private double[] _driveShares = [], _driveStuck = [];
        private double _degradedPlanAt = double.NegativeInfinity, _driveClock, _trialAt, _trialAfterS = TrialAfterS;
        private int _trialDrive = -1;
        private bool _driveHealthReady, _degradedDrives;

        /// <summary>What the simulated drives do with their orders. Only the scenario sets it, and only the physics uses it.</summary>
        public SimulatedDrives SimulatedDrives => _simulatedDrives;

        /// <summary>Null for a vehicle whose level motion is not known well enough for this, such as one in the air or on wheels.</summary>
        public DriveHealth? DriveHealth => _levelAuthority is { } a ? new([.. _driveShares], [.. _driveStuck], CanSteer, a, _degradedDrives, _degradedDrives ? _degradedPlan?.ClearanceM : null) : null;

        /// <summary>With a stuck drive the hull is pushed all the time, so it also counts as one that cannot be steered in the usual way.</summary>
        public bool CanSteer => _levelAuthority is not { } a || (a.CanSteer && Array.TrueForAll(_driveStuck, n => n == 0));

        private void PrepareDriveHealth()
        {
            _driveHealthReady = true;
            if (!ReadBool(_config, "Control:FaultTolerantSteering", true) || _activeVehicleContext.Profile is not { } p || !_activeVehicleContext.HasProfile ||
                p.Simulation.Medium != SimMediumKind.SurfaceWater || p.Actuation.HasSailAuthority || p.Actuation.HasRudderAuthority || !p.Simulation.EnableHydrodynamicDrag ||
                p.Physical.Hydrodynamics is not { Enabled: true } h) return;
            var thrusters = _actuatorManager.Thrusters;
            if (thrusters.Count is 0 or > 8 || thrusters.Any(t => Math.Abs(t.ForceDir.Z) > 0.2)) return;
            var m = p.Physical.Mass;
            var hull = new PlanarHull(m.MassKg, m.InertiaKgM2.Z, h.LinearDrag.X, h.QuadraticDrag.X, h.LinearDrag.Y, h.QuadraticDrag.Y, h.AngularLinearDrag.Z, h.AngularQuadraticDrag.Z);
            if (!hull.IsKnown) return;
            (_planarHull, _levelThrusters) = (hull, [.. thrusters.Select(t => new LevelThruster(t.Position.X, t.Position.Y, t.ForceDir.X, t.ForceDir.Y, t.CanReverse ? -t.MaxReverseThrustN : 0, t.MaxForwardThrustN))]);
            _driveEstimate = new(hull, _levelThrusters) { FlowChangeMps = ReadDouble(_config, "Control:FlowChangeMps", 0) };
            (_driveShares, _driveStuck) = ([.. thrusters.Select(_ => 1.0)], new double[thrusters.Count]);
            _levelAuthority = LevelAuthority.Of(_levelThrusters, _driveShares);
        }

        private bool IsFresh(in Hydronom.Core.Fusion.Models.FusionComponentEvidence e) =>
            e.Mode is Hydronom.Core.Fusion.Models.FusionComponentMode.Measured or Hydronom.Core.Fusion.Models.FusionComponentMode.Derived && e.Observation is { } o && (NowUtc() - o.CaptureUtc).TotalSeconds < 0.35;

        private static PlanarState Level(VehicleState s) => new(s.Position.X, s.Position.Y, s.Orientation.YawDeg * Math.PI / 180, s.LinearVelocity.X, s.LinearVelocity.Y, s.AngularVelocity.Z * Math.PI / 180);

        /// <summary>After each step: compares what the drives were told with what the vehicle measures of its own motion.</summary>
        private void UpdateDriveHealth(double dt)
        {
            if (!_driveHealthReady) PrepareDriveHealth();
            if (_driveEstimate is not { } estimate) return;
            _driveClock += dt;
            var thrusters = _actuatorManager.Thrusters;
            for (int i = 0; i < thrusters.Count; i++) estimate.Report(i, thrusters[i].IsHealthy);
            bool looks = ReadBool(_config, "Control:EstimateDriveHealth", false);
            if (looks && AutonomyState is { } state)
            {
                bool driven = _lastForceBody != Vec3.Zero || _lastTorqueBody != Vec3.Zero;
                double[] ordered = driven && _actuationGate.LastExternalHydRustResult is { Succeeded: true } rust && rust.ThrustsNewtons.Length == thrusters.Count ? rust.ThrustsNewtons : new double[thrusters.Count];
                var evidence = _runtimeTelemetryRuntime?.Pipeline.StateStore.Current.TemporalEvidence;
                // A value that nothing measures any more stays as it was. It says nothing about the drives.
                if (evidence is { AngularVelocity: var turn } && !IsFresh(turn)) estimate.Pause();
                else estimate.Observe(Level(state), ordered, evidence is not { HorizontalVelocity: var speed } || IsFresh(speed), dt);
            }
            bool changed = false;
            TryDrivesAgain(estimate, thrusters);
            for (int i = 0; i < _driveShares.Length; i++)
            {
                var e = estimate.Of(i);
                double share = i == _trialDrive ? Math.Max(TrialShare, e.Share) : e.Share < 0.1 ? 0 : Math.Round(e.Share, 2);
                // A stuck drive does not follow its order at all.
                if (e.StuckN != 0) share = 0;
                // The share is followed in steps: each change makes the plan and the allocation new.
                if (Math.Abs(share - _driveShares[i]) > 0.06 || (share is 0 or 1 && share != _driveShares[i])) (_driveShares[i], changed) = (share, true);
                if (Math.Abs(e.StuckN - _driveStuck[i]) > 1.5 || (e.StuckN == 0 && _driveStuck[i] != 0)) (_driveStuck[i], changed) = (e.StuckN, true);
            }
            if (!changed) return;
            _actuatorManager.SetThrusterShares(_driveShares);
            _levelAuthority = LevelAuthority.Of(_levelThrusters, _driveShares);
        }

        private void TryDrivesAgain(ActuatorHealthEstimator estimate, IReadOnlyList<Thruster> thrusters)
        {
            if (_trialDrive >= 0)
            {
                if (_driveClock - _trialAt < TrialS) return;
                (_trialDrive, _trialAt) = (-1, _driveClock);
                return;
            }
            int dead = -1;
            for (int i = 0; i < thrusters.Count && dead < 0; i++) if (thrusters[i].IsHealthy && estimate.Of(i) is { Share: < 0.1, StuckN: 0 }) dead = i;
            if (dead < 0) { (_trialAt, _trialAfterS) = (_driveClock, TrialAfterS); return; }
            if (_driveClock - _trialAt < _trialAfterS || AutonomyState is not { } here) return;
            // Never while something is near: the plan would count on thrust that is probably not there.
            if (_degradedPlan is { ClearanceM: < TrialClearM }) return;
            var now = NowUtc();
            if (_loopWorld.ActiveObjects.Any(o => o.BlocksWay && Moves(o) && Math.Sqrt(Math.Pow(o.PositionAt(now).X - here.Position.X, 2) + Math.Pow(o.PositionAt(now).Y - here.Position.Y, 2)) < TrialFreeM + o.FootprintRadiusM)) return;
            (_trialDrive, _trialAt) = (dead, _driveClock);
            // In a trial the hull drives as if the drive worked, and the wind gains on it. The more of them fail, the longer the wait.
            _trialAfterS = Math.Min(TrialAtMostAfterS, 1.4 * _trialAfterS);
            estimate.Doubt(dead);
        }

        /// <summary>
        /// The order for a hull that its drives cannot steer any more. The usual control asks for a turn and for thrust ahead as if each could be had alone. Here the
        /// way comes first: a search over what the drives can still give, away from all that comes near. Null while the usual control can drive.
        /// </summary>
        private DecisionCommand? DriveDegraded(ControlIntent intent, VehicleState state, DateTime nowUtc, double dt)
        {
            if (CanSteer || _planarHull is not { } hull || _driveEstimate is not { } estimate)
            {
                if (_degradedDrives) (_degradedDrives, _degradedPlan) = (false, null);
                return null;
            }
            if (!_degradedDrives)
            {
                _degradedPlanner ??= new(hull, _levelThrusters);
                // Force and moment of all drives together have to stay below what the limiter lets change in a second.
                double ahead = 0, turn = 0;
                for (int i = 0; i < _levelThrusters.Length; i++) if (_driveShares[i] > 0) (ahead, turn) = (ahead + Math.Abs(_levelThrusters[i].DirX), turn + Math.Abs(_levelThrusters[i].ArmM));
                _degradedPlanner.ThrustPerS = Math.Min(ahead > 1e-6 ? _limiter.ThrottleRatePerSec / ahead : double.PositiveInfinity, turn > 1e-6 ? _limiter.RudderRatePerSec / turn : double.PositiveInfinity);
                _degradedPlanner.Reset(_actuationGate.LastExternalHydRustResult is { Succeeded: true } told ? told.ThrustsNewtons : []);
                (_degradedDrives, _degradedPlanAt) = (true, double.NegativeInfinity);
            }
            if (_driveClock - _degradedPlanAt < DegradedMotionPlanner.SegmentS - 1e-6 && _degradedPlan is not null) return Order(dt);
            _degradedPlanAt = _driveClock;
            var s = Level(state);
            double own = _activeVehicleContext.Profile?.Physical.CollisionRadiusM ?? 0.5, reach = 25 + 6 * DegradedMotionPlanner.HorizonS;
            var carried = estimate.WorldForceN;
            var (driftX, driftY) = _degradedPlanner!.DriftOf(s, new(carried.X, carried.Y, 0, 0, 0));
            double drift = Math.Sqrt(driftX * driftX + driftY * driftY);
            var threats = _loopWorld.ActiveObjects.Where(o => o.BlocksWay && o.FootprintRadiusM > 0.01).Select(o =>
            {
                var (x, y) = o.PositionAt(nowUtc);
                return new PlanarThreat(x, y, Moves(o) ? o.VelocityX : 0, Moves(o) ? o.VelocityY : 0, o.FootprintRadiusM + own);
            }).Where(o => Math.Sqrt(Math.Pow(o.X - s.X, 2) + Math.Pow(o.Y - s.Y, 2)) < (o.Vx == 0 && o.Vy == 0 ? 35 + DegradedMotionPlanner.DriftAheadS * drift : reach) + o.RadiusM).ToArray();
            double fx = 0, fy = 0, m = 0;
            for (int i = 0; i < _driveStuck.Length; i++)
            {
                fx += _driveStuck[i] * _levelThrusters[i].DirX;
                fy += _driveStuck[i] * _levelThrusters[i].DirY;
                m += _driveStuck[i] * _levelThrusters[i].ArmM;
            }
            var push = estimate.WorldForceN;
            // A place far away draws no more than one at the edge of what the vehicle can reach.
            double dx = intent.TargetPosition.X - s.X, dy = intent.TargetPosition.Y - s.Y, far = Math.Max(1, Math.Sqrt(dx * dx + dy * dy) / 25);
            _degradedPlan = _degradedPlanner!.Plan(_driveClock, s, s.X + dx / far, s.Y + dy / far, threats, _driveShares, new(push.X, push.Y, fx, fy, m));
            return Order(dt);
        }

        private DecisionCommand Order(double dt)
        {
            var (fx, fy, m) = _degradedPlanner!.Advance(dt, _driveShares);
            return new() { Fx = fx, Fy = fy, Tz = m };
        }

        /// <summary>Force and moment that act on the simulated hull. They differ from what the allocation reports only while a drive is faulty.</summary>
        private (Vec3 Force, Vec3 Torque) ThroughSimulatedDrives(Hydronom.Runtime.Control.SimulationActuationResult gated, double dt)
        {
            var (force, torque) = (gated.WrenchState.LinearForce, gated.WrenchState.AngularTorque);
            bool driven = force != Vec3.Zero || torque != Vec3.Zero;
            var thrusters = _actuatorManager.Thrusters;
            double[] ordered = driven && _actuationGate.LastExternalHydRustResult is { Succeeded: true } rust && rust.ThrustsNewtons.Length == thrusters.Count ? rust.ThrustsNewtons : new double[thrusters.Count];
            return _simulatedDrives.Apply(thrusters, ordered, force, torque, dt, Array.Exists(_driveShares, s => s < 1));
        }
    }
}
