using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Hydronom.Contracts;
using Hydronom.Core.Domain;
using Hydronom.Core.Time;
using Hydronom.Data.Archive;
using Hydronom.Data.Replay;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.Dynamics;
using Hydronom.Simulation.Engine;
using Xunit;

namespace Hydronom.Data.Tests.Replay;

/// <summary>
/// HYD-F13-02: Verifies file-backed deterministic replay (< 1e-12 drift, Replay provenance,
/// zero live commands emitted) and digital twin comparator axis/magnitude/first-divergence detection.
/// </summary>
public sealed class DeterministicReplayAndComparatorTests
{
    private static readonly DateTime EpochUtc = new(2026, 8, 1, 10, 0, 0, DateTimeKind.Utc);

    private static List<TelemetryEnvelopeV1> RunSimulationTrajectory(
        double massKg,
        Vec3 appliedForceBody,
        int steps = 60)
    {
        var clock = new DeterministicSimulationClock(EpochUtc, TimeSpan.FromMilliseconds(50));
        var parameters = new RigidBody6DofParameters(
            MassKg: massKg,
            InertiaBody: InertiaTensor3x3.FromDiagonal(3.0, 4.0, 5.0));
        var dynamics = new CompositeDynamicsModel(
            new IDynamicsModel[] { new LinearDampingDynamicsModel(new Vec3(8.0, 12.0, 15.0), new Vec3(2.0, 2.0, 3.0)) },
            includeExternalControlWrench: true);

        var engine = new SimulationEngine(parameters, dynamicsModel: dynamics, clock: clock);
        var prov = new DomainProvenanceV1
        {
            SchemaVersion = DomainProvenanceV1.Version,
            SchemaId = DomainProvenanceV1.SchemaIdValue,
            SourceDomain = DataSourceDomainV1.SimulationEstimated,
            ClockDomain = ClockDomainV1.Simulation,
            IsSimulated = true,
            IsReplay = false,
            SourceSystem = "sim-engine-v1"
        };

        var frames = new List<TelemetryEnvelopeV1>(steps);
        for (int i = 0; i < steps; i++)
        {
            var snap = engine.Step(new Wrench6Dof(appliedForceBody, Vec3.Zero));
            var st = engine.CurrentState;
            var motion = new VehicleMotionV1
            {
                SchemaVersion = VehicleMotionV1.Version,
                SchemaId = VehicleMotionV1.SchemaIdValue,
                VehicleId = "mavera-usv",
                Provenance = prov,
                SampleTimestampUtc = snap.SimulationUtc,
                ReferenceFrameId = "odom",
                BodyFrameId = "base_link",
                ReferenceConvention = "ENU",
                BodyConvention = "FLU",
                PositionUnit = "m",
                LinearVelocityUnit = "m/s",
                AngularVelocityUnit = "rad/s",
                PositionM = new Vector3SiV1(st.PositionWorldM.X, st.PositionWorldM.Y, st.PositionWorldM.Z),
                Orientation = new QuaternionV1(st.Orientation.Qw, st.Orientation.Qx, st.Orientation.Qy, st.Orientation.Qz),
                LinearVelocityMps = new Vector3SiV1(st.LinearVelocityWorldMps.X, st.LinearVelocityWorldMps.Y, st.LinearVelocityWorldMps.Z),
                AngularVelocityRadPerSec = new Vector3SiV1(st.AngularVelocityBodyRadPerSec.X, st.AngularVelocityBodyRadPerSec.Y, st.AngularVelocityBodyRadPerSec.Z)
            };

            frames.Add(TelemetryEnvelopeV1.Wrap(
                messageId: $"msg-{i}",
                vehicleId: "mavera-usv",
                sequence: i + 1,
                provenance: prov,
                domainTimestampUtc: snap.SimulationUtc,
                payloadSchemaId: VehicleMotionV1.SchemaIdValue,
                payloadSchemaVersion: VehicleMotionV1.Version,
                payload: motion,
                simulationElapsedSeconds: snap.ElapsedSeconds));
        }

        return frames;
    }

    [Fact]
    public void IdenticalReplay_HasZeroDrift_ReplayProvenance_AndZeroLiveCommands_WhilePerturbedTwinReportsExactAxisAndMagnitude()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "hydronom_replay_" + Guid.NewGuid().ToString("N"));
        try
        {
            // 1. Run baseline 6-DOF simulation (25 kg, pure surge 20 N) and seal into HydronomRunArchive
            var baselineFrames = RunSimulationTrajectory(massKg: 25.0, appliedForceBody: new Vec3(20.0, 0.0, 0.0), steps: 60);
            var metadata = new RunArchiveMetadata(
                RunId: "replay-run-01",
                VehicleId: "mavera-usv",
                ProfileId: "hydronom_surface_mk1",
                ProfileDigest: new string('a', 64),
                ScenarioId: "surge-cruise-baseline",
                ScenarioDigest: new string('b', 64),
                GitCommitSha: "deadbeef",
                SoftwareVersion: "0.2.0",
                RandomSeed: 4242,
                ClockDomain: ClockDomainV1.Simulation,
                CreatedUtc: EpochUtc);

            using (var writer = new HydronomRunArchiveWriter(tempDir, metadata))
            {
                for (int i = 0; i < baselineFrames.Count; i++)
                {
                    writer.AppendTelemetry(baselineFrames[i]);
                    writer.AppendDecision(new RunArchiveDecisionRecord(
                        Sequence: i + 1,
                        TimestampUtc: baselineFrames[i].DomainTimestampUtc.UtcDateTime,
                        TaskRevision: 1,
                        WorldRevision: 1,
                        DecisionSource: "AdvancedDecision",
                        Summary: $"SURGE_CRUISE_{i / 20}",
                        Allowed: true,
                        ReasonCode: "OK"));
                }
                writer.Seal();
            }

            // 2. Replay from sealed archive + compare against identical re-run
            List<TelemetryEnvelopeV1> replayedFrames;
            using (var replay = DeterministicReplayEngine.Open(tempDir, TimeSpan.FromMilliseconds(50)))
            {
                var steps = replay.ReplayAll();
                Assert.Equal(60, steps.Count);
                Assert.Equal(0, replay.LiveCommandsEmitted);
                Assert.All(steps, s =>
                {
                    Assert.Equal(0, s.LiveCommandsEmitted);
                    Assert.Equal(DataSourceDomainV1.Replay, s.ReplayedEnvelope.Provenance.SourceDomain);
                    Assert.Equal(ClockDomainV1.Replay, s.ReplayedEnvelope.Provenance.ClockDomain);
                    Assert.True(s.ReplayedEnvelope.Provenance.IsReplay);
                });
                replayedFrames = steps.Select(s => s.ReplayedEnvelope).ToList();

                // Offline decision recalculation matches 100%, zero live commands
                var recalcOk = replay.RecalculateAndCompareDecisions((_, idx) => $"SURGE_CRUISE_{idx / 20}");
                Assert.True(recalcOk.AllMatched);
                Assert.Null(recalcOk.FirstDivergenceStepIndex);
                Assert.Equal(0, recalcOk.LiveCommandsEmitted);

                // Deliberate decision divergence at step 25 is pinpointed exactly
                var recalcDiv = replay.RecalculateAndCompareDecisions((_, idx) =>
                    idx == 25 ? "AVOID_OBSTACLE" : $"SURGE_CRUISE_{idx / 20}");
                Assert.False(recalcDiv.AllMatched);
                Assert.Equal(25L, recalcDiv.FirstDivergenceStepIndex);
                Assert.Equal("AVOID_OBSTACLE", recalcDiv.ActualAtDivergence);
            }

            var identicalRerun = RunSimulationTrajectory(massKg: 25.0, appliedForceBody: new Vec3(20.0, 0.0, 0.0), steps: 60);
            var exactReport = DigitalTwinComparator.CompareEnvelopes(replayedFrames, identicalRerun, tolerance: 1e-12);
            Assert.True(exactReport.IsExactDeterministicMatch);
            Assert.Null(exactReport.FirstDivergenceStepIndex);
            Assert.True(exactReport.MaxPositionErrorM < 1e-12);
            Assert.True(exactReport.MaxVelocityErrorMps < 1e-12);
            Assert.Equal("None", exactReport.DominantDriftAxis);

            // 3. Deliberate physical parameter perturbation (+25% mass -> 31.25 kg): comparator pinpoints Position.X & exact drift
            var heavierTwin = RunSimulationTrajectory(massKg: 31.25, appliedForceBody: new Vec3(20.0, 0.0, 0.0), steps: 60);
            var driftReport = DigitalTwinComparator.CompareEnvelopes(replayedFrames, heavierTwin, tolerance: 1e-6);
            Assert.False(driftReport.IsExactDeterministicMatch);
            Assert.Equal(0L, driftReport.FirstDivergenceStepIndex); // immediate acceleration difference on step 0
            Assert.Equal("Position.X", driftReport.DominantDriftAxis);
            Assert.True(driftReport.DominantDriftMagnitude > 0.25, $"Expected surge drift > 0.25m, got {driftReport.DominantDriftMagnitude}");

            // Heavier hull lags behind baseline -> negative signed error on Position.X
            var posXMetric = driftReport.PerAxisMetrics.Single(m => m.AxisName == "Position.X");
            Assert.True(posXMetric.SignedErrorAtPeak < -0.25);

            // 4. Negative: tampering telemetry.ndjson causes replay Open() to fail closed!
            File.AppendAllText(Path.Combine(tempDir, RunArchiveManifestV1.TelemetryStreamFileName), "\n");
            Assert.Throws<InvalidDataException>(() =>
                DeterministicReplayEngine.Open(tempDir, TimeSpan.FromMilliseconds(50)));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
