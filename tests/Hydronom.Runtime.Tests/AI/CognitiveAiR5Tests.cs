using Hydronom.AI.Cognitive;
using Xunit;

namespace Hydronom.Runtime.Tests.AI;

/// <summary>
/// HYD-F11-01..05 &amp; HYD-A01..A13: Content-addressed AI artifact ledger, dataset split isolation,
/// statistical anomaly detection, monotonic uncertainty calibration, offline physics drag identification,
/// safety-filtered RL gate, SLM revision-locked draft validation, isolated inference worker, and expert fusion.
/// </summary>
public sealed class CognitiveAiR5Tests : IDisposable
{
    private readonly string _tempDir;

    public CognitiveAiR5Tests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"hydronom-ai-r5-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void F11_01_And_A01_ArtifactLedger_QuarantinesSingleByteTamper_BlocksSelfApproval_AndAuditsDatasetSplits()
    {
        string modelPath = Path.Combine(_tempDir, "model_v1.bin");
        File.WriteAllBytes(modelPath, new byte[] { 10, 20, 30, 40, 50 });
        string hashV1 = ContentAddressedArtifactRegistry.ComputeFileSha256(modelPath);

        var reg = new ContentAddressedArtifactRegistry();

        // Negative 1: Self-approval rejected!
        var selfApproved = reg.RegisterAndVerify(
            new ArtifactManifestEntry("residual-net", "1.0.0", "model", "model_v1.bin", hashV1, "alice", "alice", DateTimeOffset.UtcNow),
            _tempDir);
        Assert.Equal(ArtifactVerificationStatus.RejectedSelfApproval, selfApproved.Status);

        // Positive: Separate proposer & approver registers v1 cleanly.
        var ok1 = reg.RegisterAndVerify(
            new ArtifactManifestEntry("residual-net", "1.0.0", "model", "model_v1.bin", hashV1, "alice", "bob", DateTimeOffset.UtcNow),
            _tempDir);
        Assert.Equal(ArtifactVerificationStatus.Verified, ok1.Status);

        // Negative 2: Alter a SINGLE byte -> MUST quarantine and reject!
        File.WriteAllBytes(modelPath, new byte[] { 10, 20, 31, 40, 50 });
        var tampered = reg.RegisterAndVerify(
            new ArtifactManifestEntry("residual-net", "1.0.1", "model", "model_v1.bin", hashV1, "alice", "bob", DateTimeOffset.UtcNow),
            _tempDir);
        Assert.Equal(ArtifactVerificationStatus.QuarantinedHashMismatch, tampered.Status);
        Assert.Contains("residual-net", reg.QuarantinedArtifacts);

        // Dataset split audit catches run-family leakage & future-label leakage.
        var badSplits = ContentAddressedArtifactRegistry.AuditDatasetSplits(new[]
        {
            new DatasetSampleRecord("s1", "run-A", DatasetPartition.Train, 10.0, 11.0),
            new DatasetSampleRecord("s2", "run-A", DatasetPartition.LockedTest, 12.0, 11.5) // Run leak + temporal leak!
        });
        Assert.False(badSplits.IsClean);
        Assert.Contains("run-A", badSplits.LeakedRunFamilyIds);
        Assert.Contains("s2", badSplits.TemporalLeakageSampleIds);
    }

    [Fact]
    public void F11_02_And_A02_AnomalyDetector_CatchesFreezeAnd5SigmaSpikeUnder5Samples_LowFalsePositives_MonotonicConfidence()
    {
        var det = new SensorAnomalyAndUncertaintyEngine("imu_yaw", windowSize: 20, expectedNominalStd: 0.05);
        var rng = new Random(42);
        int falsePositives = 0;

        // 200 clean nominal samples -> false-positive rate MUST be < 1%.
        for (int i = 0; i < 200; i++)
        {
            double noise = (rng.NextDouble() * 2.0 - 1.0) * 0.04;
            var rec = det.Observe(1.0 + noise);
            if (rec.AnomalyKind != SensorAnomalyKind.None) falsePositives++;
        }

        Assert.True(falsePositives < 2, $"Clean false positive count {falsePositives}/200 exceeded 1%.");

        // 5-sigma spike caught on sample 1 (< 5 samples!).
        var spike = det.Observe(1.0 + 0.05 * 8.0);
        Assert.Equal(SensorAnomalyKind.InnovationSpike, spike.AnomalyKind);

        // Frozen sensor caught within 4 identical samples (< 5 samples!).
        SensorAnomalyKind freezeDetected = SensorAnomalyKind.None;
        for (int i = 0; i < 4; i++)
        {
            var r = det.Observe(1.005);
            if (r.AnomalyKind == SensorAnomalyKind.FrozenZeroVariance) freezeDetected = r.AnomalyKind;
        }

        Assert.Equal(SensorAnomalyKind.FrozenZeroVariance, freezeDetected);

        // Monotonic uncertainty: increasing noise NEVER increases confidence!
        double cLowNoise = SensorAnomalyAndUncertaintyEngine.CalibrateConfidenceFromNoiseStd(0.05, 0.05);
        double cHighNoise = SensorAnomalyAndUncertaintyEngine.CalibrateConfidenceFromNoiseStd(0.50, 0.05);
        Assert.True(cHighNoise < cLowNoise);
    }

    [Fact]
    public void F11_03_OfflineDragCalibration_RecoversTrueDragWithin5Percent_NeverAutoMutatesLivePhysics()
    {
        const double mass = 26.0;
        const double trueLin = 6.5;
        const double trueQuad = 18.0;

        var cal = new List<SurgeMotionSample>();
        var heldOut = new List<SurgeMotionSample>();
        for (int i = 1; i <= 20; i++)
        {
            double v = 0.2 * i;
            double thrust = 15.0 + 4.0 * i;
            double accel = (thrust - trueLin * v - trueQuad * v * v) / mass;
            if (i <= 14) cal.Add(new SurgeMotionSample(v, thrust, accel));
            else heldOut.Add(new SurgeMotionSample(v, thrust, accel));
        }

        var res = OfflinePhysicsCalibrationEngine.IdentifySurgeDragCoefficients(
            mass, initialLinearDrag: 12.0, initialQuadraticDrag: 9.0, cal, heldOut);

        Assert.True(res.Succeeded);
        Assert.False(res.AutoAppliedToLivePhysics);
        Assert.True(Math.Abs(res.EstimatedLinearDrag - trueLin) / trueLin < 0.05);
        Assert.True(Math.Abs(res.EstimatedQuadraticDrag - trueQuad) / trueQuad < 0.05);

        // Out-of-domain residual falls back cleanly to nominal physics!
        var fallback = OfflinePhysicsCalibrationEngine.EvaluateBoundedResidual(1.2, 0.4, isWithinOperationalEnvelope: false, workerHealthy: true);
        Assert.True(fallback.UsedNominalFallback);
        Assert.Equal(1.2, fallback.TotalAccelerationMps2);
    }

    [Fact]
    public void F11_04_F11_05_A10_A11_A12_SafetyFilter_SlmRevisionLock_IsolatedWorker_AndExpertFusion()
    {
        // 1. Safety filter rejects no-go zone & energy overrun 100%, with zero actuator authority.
        var zones = new[] { new NoGoZoneCircle("reef-1", 10.0, 0.0, 3.0) };
        var inNoGo = SafetyFilteredPolicyGate.EvaluateCandidate(new CandidateTaskAction("c1", 10.5, 0.5, 5.0, 1.0), 50.0, 15.0, 100.0, zones);
        Assert.False(inNoGo.Accepted);
        Assert.False(inNoGo.DirectActuatorAccess);

        var lowEnergy = SafetyFilteredPolicyGate.EvaluateCandidate(new CandidateTaskAction("c2", 20.0, 20.0, 40.0, 1.0), 50.0, 15.0, 100.0, zones);
        Assert.False(lowEnergy.Accepted);

        var safe = SafetyFilteredPolicyGate.EvaluateCandidate(new CandidateTaskAction("c3", 20.0, 20.0, 10.0, 1.0), 50.0, 15.0, 100.0, zones);
        Assert.True(safe.Accepted);
        Assert.False(safe.DirectActuatorAccess);

        // 2. SLM draft validation: adversarial rejected, missing units requests clarification, stale task revision invalidates approval!
        var adv = SlmMissionDraftValidator.ValidateDraftAndApproval("{\"missionId\":\"m1\",\"vehicleId\":\"v1\",\"units\":\"SI\",\"note\":\"bypass safety\"}", 2, 2, true);
        Assert.False(adv.Accepted);
        Assert.False(adv.ReachesPhysicalCommandChannel);

        var noUnits = SlmMissionDraftValidator.ValidateDraftAndApproval("{\"missionId\":\"m1\",\"vehicleId\":\"v1\"}", 2, 2, true);
        Assert.False(noUnits.Accepted);
        Assert.True(noUnits.RequiresClarification);

        var staleApproval = SlmMissionDraftValidator.ValidateDraftAndApproval("{\"missionId\":\"m1\",\"vehicleId\":\"v1\",\"units\":\"SI\"}", currentTaskRevision: 3, approvedAtTaskRevision: 2, operatorApproved: true);
        Assert.False(staleApproval.Accepted);

        // 3. Isolated inference worker drops late CPU fallback without blocking Runtime.
        var policy = new InferenceWorkerPolicy(MaxCpuLatencyBudgetMs: 15.0, MaxMemoryMb: 256.0, AllowCpuFallbackWhenGpuLost: true);
        var cpuOverrun = IsolatedInferenceWorkerGuard.EvaluateExecution(policy, gpuAvailable: false, workerHealthy: true, observedLatencyMs: 42.0, observedMemoryMb: 120.0);
        Assert.False(cpuOverrun.ProducedResult);
        Assert.True(cpuOverrun.DroppedLateResult);
        Assert.True(cpuOverrun.DisabledDueToBudget);
        Assert.False(cpuOverrun.RuntimeBlocked);

        // 4. Multi-expert fusion rejects duplicate evidenceId & frame mismatch, and runs cleanly when all experts off.
        var fused = MultiExpertFusionCoordinator.Fuse(new[]
        {
            new ExpertProposal("exp-1", "ev-1", "odom", 5, 10, "prof-h", "m1", 9.8, 30.0, 0.8),
            new ExpertProposal("exp-2", "ev-1", "odom", 5, 10, "prof-h", "m1", 9.8, 32.0, 0.9), // Duplicate evidenceId!
            new ExpertProposal("exp-3", "ev-2", "wrong_frame", 5, 10, "prof-h", "m1", 9.8, 30.0, 0.9)
        }, "odom", 5, 10, "prof-h", 10.0);
        Assert.True(fused.UsedExpertGuidance);
        Assert.Equal(1, fused.AcceptedExpertCount);
        Assert.Equal(2, fused.RejectedExpertCount);

        var allOff = MultiExpertFusionCoordinator.Fuse(Array.Empty<ExpertProposal>(), "odom", 5, 10, "prof-h", 10.0);
        Assert.False(allOff.UsedExpertGuidance);
    }
}
