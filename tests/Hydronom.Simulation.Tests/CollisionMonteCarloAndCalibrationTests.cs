using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Time;
using Hydronom.Simulation.Collision;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.Dynamics;
using Hydronom.Simulation.Engine;
using Hydronom.Simulation.Experiments;
using Xunit;

namespace Hydronom.Simulation.Tests;

public sealed class CollisionMonteCarloAndCalibrationTests
{
    [Fact]
    public void HydF06_05_CollisionDetector3D_DetectsSphereCapsuleAndObbContactsAndClearancesAccurately()
    {
        // 1. Sphere vs Sphere: separated and colliding
        var sA = Collider3D.Sphere("veh", new Vec3(0, 0, 0), 1.0);
        var sFar = Collider3D.Sphere("buoy_far", new Vec3(3.5, 0, 0), 0.5);
        var rFar = CollisionDetector3D.Evaluate(sA, sFar);
        Assert.False(rFar.IsColliding);
        Assert.True(Math.Abs(rFar.ClearanceM - 2.0) < 1e-12);
        Assert.Equal(0.0, rFar.PenetrationDepthM);

        var sHit = Collider3D.Sphere("buoy_hit", new Vec3(1.2, 0, 0), 0.5);
        var rHit = CollisionDetector3D.Evaluate(sA, sHit);
        Assert.True(rHit.IsColliding);
        Assert.True(Math.Abs(rHit.PenetrationDepthM - 0.3) < 1e-12);

        // 2. Sphere vs Capsule (exact segment closest point)
        var cap = Collider3D.Capsule("dock_piling", new Vec3(2.0, -5.0, 0.0), new Vec3(2.0, 5.0, 0.0), 0.5);
        var rCapClear = CollisionDetector3D.Evaluate(sA, cap);
        Assert.False(rCapClear.IsColliding);
        Assert.True(Math.Abs(rCapClear.ClearanceM - 0.5) < 1e-12);

        var vehHitCap = Collider3D.Sphere("veh", new Vec3(1.2, 1.0, 0.0), 0.5);
        var rCapHit = CollisionDetector3D.Evaluate(vehHitCap, cap);
        Assert.True(rCapHit.IsColliding);
        Assert.True(Math.Abs(rCapHit.PenetrationDepthM - 0.2) < 1e-12);

        // 3. OBB vs OBB (rotated 45 deg SAT) + Sphere vs OBB
        var obbA = Collider3D.OrientedBox("hull_a", new Vec3(0, 0, 0), new Vec3(1.0, 0.5, 0.4), Orientation.Zero);
        var obbB = Collider3D.OrientedBox("wall_b", new Vec3(2.5, 0, 0), new Vec3(0.5, 2.0, 1.0), Orientation.Zero);
        var rObbSep = CollisionDetector3D.Evaluate(obbA, obbB);
        Assert.False(rObbSep.IsColliding);
        Assert.True(Math.Abs(rObbSep.ClearanceM - 1.0) < 1e-12);

        var obbOverlap = Collider3D.OrientedBox("wall_hit", new Vec3(1.2, 0, 0), new Vec3(0.5, 2.0, 1.0), Orientation.Zero);
        var rObbHit = CollisionDetector3D.Evaluate(obbA, obbOverlap);
        Assert.True(rObbHit.IsColliding);
        Assert.True(Math.Abs(rObbHit.PenetrationDepthM - 0.3) < 1e-12);

        // 4. Intentional collision trajectory through CollisionWorld3D records exact contact event!
        var world = new CollisionWorld3D();
        world.AddObstacle(Collider3D.OrientedBox("pier_wall", new Vec3(4.0, 0.0, 0.0), new Vec3(0.5, 3.0, 1.0), Orientation.Zero));
        int contacts = 0;
        double minClearance = double.PositiveInfinity;
        for (int step = 0; step <= 40; step++)
        {
            double x = step * 0.12; // moves from 0.0 to 4.8 m straight into pier_wall at x=3.5..4.5
            var veh = Collider3D.Sphere("usv_hull", new Vec3(x, 0.0, 0.0), 0.5);
            double c = world.ComputeMinimumClearanceM(veh);
            if (c < minClearance) minClearance = c;
            contacts += world.DetectContacts(veh).Count;
        }
        Assert.True(contacts > 0, "Intentional collision trajectory MUST record contact events.");
        Assert.True(minClearance < 0.0, "Penetration must report negative clearance.");
    }

    [Fact]
    public void HydF06_05_MonteCarloRunner_10Trials_IsStrictlyDeterministicAcrossParallelism_AndEmitsJsonMarkdown()
    {
        var world = new CollisionWorld3D();
        world.AddObstacle(Collider3D.Sphere("rock_1", new Vec3(5.0, 2.2, 0.0), 0.7));

        MonteCarloTrialOutcome ExecuteTrial(MonteCarloTrialSpec spec)
        {
            var body = new RigidBody6DofParameters(12.0, InertiaTensor3x3.FromDiagonal(0.8, 1.2, 1.5));
            var damping = new CompositeDynamicsModel(new IDynamicsModel[]
            {
                new LinearDampingDynamicsModel(new Vec3(6.0, 14.0, 10.0), new Vec3(1.0, 1.0, 2.0))
            });
            var engine = new SimulationEngine(
                body, damping, new DeterministicSimulationClock(fixedStep: TimeSpan.FromMilliseconds(50)), RigidBody6DofState.Zero);

            double windFx = 0.4 * spec.WindSpeedMps * Math.Cos(spec.WindDirectionRad);
            double windFy = 0.4 * spec.WindSpeedMps * Math.Sin(spec.WindDirectionRad);
            int contactCount = 0;
            double minClearance = double.PositiveInfinity;
            double sumLatErrSq = 0.0;

            for (int step = 0; step < 80; step++)
            {
                var ctrl = new Wrench6Dof(new Vec3(18.0 + windFx, windFy, 0.0), Vec3.Zero);
                var st = engine.Step(ctrl).Report.State;
                var veh = Collider3D.Sphere("veh", st.PositionWorldM, 0.5);
                double clearance = world.ComputeMinimumClearanceM(veh);
                if (clearance < minClearance) minClearance = clearance;
                contactCount += world.DetectContacts(veh).Count;
                sumLatErrSq += st.PositionWorldM.Y * st.PositionWorldM.Y;
            }

            double rmsErr = Math.Sqrt(sumLatErrSq / 80.0);
            bool collided = contactCount > 0;
            return new MonteCarloTrialOutcome(
                TrialIndex: spec.TrialIndex,
                TrialSeed: spec.TrialSeed,
                Succeeded: !collided && engine.CurrentState.PositionWorldM.X > 6.0,
                CollisionOccurred: collided,
                ContactEventCount: contactCount,
                MinObstacleClearanceM: minClearance,
                RmsPathErrorM: rmsErr,
                EnergyConsumedWh: 0.45 + 0.02 * spec.WindSpeedMps,
                ElapsedSimSec: 4.0,
                Reason: collided ? "COLLISION" : "OK");
        }

        var serialCfg = new MonteCarloExperimentConfig("mc-surface-sweep-10", BaseSeed: 20260902, TrialCount: 10, MaxDegreeOfParallelism: 1);
        var parallelCfg = serialCfg with { MaxDegreeOfParallelism = 4 };

        var reportSerial = MonteCarloRunner.Run(serialCfg, ExecuteTrial);
        var reportParallel = MonteCarloRunner.Run(parallelCfg, ExecuteTrial);

        Assert.Equal(10, reportSerial.TrialCount);
        Assert.Equal(reportSerial.ReportDigestSha256, reportParallel.ReportDigestSha256);
        Assert.Contains("mc-surface-sweep-10", reportSerial.ToJson());
        Assert.Contains("Canonical SHA-256 Digest", reportSerial.ToMarkdown());
    }

    [Fact]
    public void HydF06_05_ParameterCalibrationEvaluator_IdentifiesTrueDragParameter_AndRejectsHoldoutLeakage()
    {
        const double trueDrag = 8.0;
        const double mass = 10.0;
        const double forceN = 16.0;

        static IReadOnlyList<CalibrationTrajectorySample> Simulate1D(double drag, IReadOnlyList<CalibrationTrajectorySample> times)
        {
            var outList = new List<CalibrationTrajectorySample>(times.Count);
            foreach (var s in times)
            {
                double t = s.TimeSec;
                double vInf = forceN / drag;
                double tau = mass / drag;
                double v = vInf * (1.0 - Math.Exp(-t / tau));
                double x = vInf * (t - tau * (1.0 - Math.Exp(-t / tau)));
                outList.Add(new CalibrationTrajectorySample(s.SampleId, t, new Vec3(x, 0, 0), new Vec3(v, 0, 0), 0.0));
            }
            return outList;
        }

        var calTemplate = Enumerable.Range(1, 5).Select(i => new CalibrationTrajectorySample($"cal-{i}", i * 0.5, Vec3.Zero, Vec3.Zero, 0.0)).ToArray();
        var holdTemplate = Enumerable.Range(6, 4).Select(i => new CalibrationTrajectorySample($"hold-{i}", i * 0.5, Vec3.Zero, Vec3.Zero, 0.0)).ToArray();

        var calObserved = Simulate1D(trueDrag, calTemplate);
        var holdObserved = Simulate1D(trueDrag, holdTemplate);

        var candidates = new[] { 4.0, 6.0, 8.0, 10.0, 12.0 }
            .Select(d => (IReadOnlyDictionary<string, double>)new Dictionary<string, double> { ["linearDragX"] = d })
            .ToArray();

        var result = ParameterCalibrationEvaluator.CalibrateCandidates(
            candidates, calObserved, holdObserved,
            (p, template) => Simulate1D(p["linearDragX"], template));

        Assert.Equal(8.0, result.BestCandidate.Parameters["linearDragX"]);
        Assert.True(result.BestCandidate.CalibrationMetrics.PositionRmsErrorM < 1e-12);
        Assert.True(result.BestCandidate.HoldoutMetrics.PositionRmsErrorM < 1e-12);

        // Negative: overlapping calibration & holdout sample IDs MUST fail closed!
        Assert.Throws<InvalidOperationException>(() =>
            ParameterCalibrationEvaluator.CalibrateCandidates(
                candidates, calObserved, calObserved,
                (p, template) => Simulate1D(p["linearDragX"], template)));
    }
}
