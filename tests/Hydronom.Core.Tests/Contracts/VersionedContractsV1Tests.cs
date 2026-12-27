using System.Text.Json;
using Hydronom.Contracts;
using Xunit;

namespace Hydronom.Core.Tests.Contracts;

public sealed class VersionedContractsV1Tests
{
    private static readonly DateTimeOffset SimTimeUtc = new(2026, 6, 15, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset RealTimeUtc = new(2026, 12, 27, 19, 0, 0, TimeSpan.Zero);

    private static DomainProvenanceV1 CreateSimTruthProvenance() => new()
    {
        SchemaVersion = DomainProvenanceV1.Version,
        SchemaId = DomainProvenanceV1.SchemaIdValue,
        SourceDomain = DataSourceDomainV1.SimulationTruth,
        ClockDomain = ClockDomainV1.Simulation,
        IsSimulated = true,
        IsReplay = false,
        SourceSystem = "hydronom-runtime",
        TruthTraceId = "sim-truth-1001"
    };

    private static DomainProvenanceV1 CreateSimEstimatedProvenance() => new()
    {
        SchemaVersion = DomainProvenanceV1.Version,
        SchemaId = DomainProvenanceV1.SchemaIdValue,
        SourceDomain = DataSourceDomainV1.SimulationEstimated,
        ClockDomain = ClockDomainV1.Simulation,
        IsSimulated = true,
        IsReplay = false,
        SourceSystem = "hydronom-runtime"
    };

    private static DomainProvenanceV1 CreatePhysicalProvenance() => new()
    {
        SchemaVersion = DomainProvenanceV1.Version,
        SchemaId = DomainProvenanceV1.SchemaIdValue,
        SourceDomain = DataSourceDomainV1.Physical,
        ClockDomain = ClockDomainV1.RealUtc,
        IsSimulated = false,
        IsReplay = false,
        SourceSystem = "hydronom-runtime"
    };

    private static DomainProvenanceV1 CreateReplayProvenance() => new()
    {
        SchemaVersion = DomainProvenanceV1.Version,
        SchemaId = DomainProvenanceV1.SchemaIdValue,
        SourceDomain = DataSourceDomainV1.Replay,
        ClockDomain = ClockDomainV1.Replay,
        IsSimulated = true,
        IsReplay = true,
        SourceSystem = "hydronom-replay",
        ReplayRunId = "run-20260615-01"
    };

    private static VehicleMotionV1 CreateValidMotion() => new()
    {
        SchemaVersion = VehicleMotionV1.Version,
        SchemaId = VehicleMotionV1.SchemaIdValue,
        VehicleId = "hydronom-uuv-main",
        Provenance = CreateSimEstimatedProvenance(),
        SampleTimestampUtc = SimTimeUtc,
        RealWallClockUtc = null,
        ReferenceFrameId = "map",
        BodyFrameId = "base_link",
        ReferenceConvention = "ENU",
        BodyConvention = "FLU",
        PositionUnit = "m",
        LinearVelocityUnit = "m/s",
        AngularVelocityUnit = "rad/s",
        PositionM = new Vector3SiV1(12.5, -4.2, -1.5),
        Orientation = QuaternionV1.Identity,
        LinearVelocityMps = new Vector3SiV1(1.1, 0.0, -0.05),
        AngularVelocityRadPerSec = new Vector3SiV1(0.0, 0.0, 0.12),
        DepthMeters = 1.5,
        Confidence = 0.94
    };

    private static SensorFusionSummaryV1 CreateValidFusionSummary()
    {
        var gpsObs = new FusionObservationV1("s-gps-1", "gps0", "sim_gps", "Gps", "gps_link", SimTimeUtc.AddMilliseconds(-20), "sim-truth-1001");
        var imuObs = new FusionObservationV1("s-imu-1", "imu0", "sim_imu", "Imu", "imu_link", SimTimeUtc.AddMilliseconds(-10), "sim-truth-1001");
        var depthObs0 = new FusionObservationV1("s-dep-0", "depth0", "sim_depth", "Depth", "depth_link", SimTimeUtc.AddMilliseconds(-110), "sim-truth-1001");
        var depthObs1 = new FusionObservationV1("s-dep-1", "depth0", "sim_depth", "Depth", "depth_link", SimTimeUtc.AddMilliseconds(-10), "sim-truth-1001");

        return new SensorFusionSummaryV1
        {
            SchemaVersion = SensorFusionSummaryV1.Version,
            SchemaId = SensorFusionSummaryV1.SchemaIdValue,
            VehicleId = "hydronom-uuv-main",
            Provenance = CreateSimTruthProvenance(),
            FrameId = "map",
            Convention = "ENU",
            EstimatorName = "capability_driven_state_estimator",
            EvaluatedUtc = SimTimeUtc,
            RealWallClockUtc = null,
            CohortStartUtc = SimTimeUtc.AddMilliseconds(-20),
            CohortEndUtc = SimTimeUtc.AddMilliseconds(-10),
            OldestObservationUtc = SimTimeUtc.AddMilliseconds(-110),
            SensorCount = 3,
            HealthySensorCount = 3,
            Confidence = 0.91,
            HasAcceptedState = true,
            HorizontalPosition = new FusionComponentEvidenceV1("Measured", gpsObs),
            VerticalPosition = new FusionComponentEvidenceV1("Measured", depthObs1),
            Yaw = new FusionComponentEvidenceV1("Measured", imuObs),
            Roll = new FusionComponentEvidenceV1("Measured", imuObs),
            Pitch = new FusionComponentEvidenceV1("Measured", imuObs),
            HorizontalVelocity = new FusionComponentEvidenceV1("Derived", gpsObs),
            VerticalVelocity = new FusionComponentEvidenceV1("Derived", depthObs1, depthObs0),
            AngularVelocity = new FusionComponentEvidenceV1("Measured", imuObs)
        };
    }

    private static ActuatorStatusV1 CreateValidActuatorStatus() => new()
    {
        SchemaVersion = ActuatorStatusV1.Version,
        SchemaId = ActuatorStatusV1.SchemaIdValue,
        VehicleId = "hydronom-uuv-main",
        Provenance = CreateSimEstimatedProvenance(),
        ObservedUtc = SimTimeUtc,
        RealWallClockUtc = null,
        BodyFrameId = "base_link",
        BodyConvention = "FLU",
        ForceUnit = "N",
        TorqueUnit = "N*m",
        Armed = true,
        EmergencyStopActive = false,
        SafetyLimiterActive = true,
        AnySaturated = false,
        RequestedForceN = new Vector3SiV1(10.0, 0.0, 0.0),
        RequestedTorqueNm = new Vector3SiV1(0.0, 0.0, 1.5),
        AppliedForceN = new Vector3SiV1(10.0, 0.0, 0.0),
        AppliedTorqueNm = new Vector3SiV1(0.0, 0.0, 1.5),
        Channels = new[]
        {
            new ActuatorChannelStatusV1
            {
                ActuatorId = "FL",
                ActuatorKind = "thruster",
                FrameId = "base_link",
                IsEnabled = true,
                IsHealthy = true,
                NormalizedCommand = 0.45,
                EffortSi = 6.2,
                EffortUnit = "N",
                IsSaturated = false,
                IsReverseClamped = false,
                TemperatureC = 32.5
            }
        }
    };

    private static MissionWorldSummaryV1 CreateValidMissionWorldSummary() => new()
    {
        SchemaVersion = MissionWorldSummaryV1.Version,
        SchemaId = MissionWorldSummaryV1.SchemaIdValue,
        VehicleId = "hydronom-uuv-main",
        Provenance = CreateSimEstimatedProvenance(),
        ObservedUtc = SimTimeUtc,
        RealWallClockUtc = null,
        FrameId = "map",
        Convention = "ENU",
        PositionUnit = "m",
        TaskRevision = 4,
        WorldRevision = 12,
        MissionId = "mission-01",
        ScenarioId = "scenario-gate",
        MissionStatus = MissionStatusV1.Running,
        ActiveStepIndex = 1,
        TotalStepCount = 3,
        ActiveObjectiveId = "obj-gate-1",
        RemainingDistanceM = 18.4,
        ObstacleCount = 2,
        RoutePoints = new[]
        {
            new WorldPointV1("wp-0", "start", new Vector3SiV1(0, 0, 0), 1.0, Active: false, Completed: true),
            new WorldPointV1("wp-1", "checkpoint", new Vector3SiV1(20, 5, -1), 1.5, Active: true, Completed: false)
        }
    };

    private static OperatorCommandV1 CreateValidWaypointCommand() => new()
    {
        SchemaVersion = OperatorCommandV1.Version,
        SchemaId = OperatorCommandV1.SchemaIdValue,
        CommandId = "cmd-0001",
        CorrelationId = "corr-0001",
        VehicleId = "hydronom-uuv-main",
        IssuerId = "operator-alice",
        IssuerRole = "Operator",
        Kind = OperatorCommandKindV1.SetTargetWaypoint,
        ClockDomain = ClockDomainV1.Simulation,
        IssuedUtc = SimTimeUtc,
        ExpiresUtc = SimTimeUtc.AddSeconds(30),
        RealWallClockUtc = null,
        ExpectedTaskRevision = 4,
        ExpectedWorldRevision = 12,
        FrameId = "map",
        Convention = "ENU",
        TargetPositionM = new Vector3SiV1(25.0, 4.0, -1.0),
        Reason = "Advance to gate checkpoint"
    };

    private static CommandAckV1 CreateValidCommandAck(OperatorCommandV1 command, bool accepted, CommandAckStatusV1 status, bool authorityGranted) => new()
    {
        SchemaVersion = CommandAckV1.Version,
        SchemaId = CommandAckV1.SchemaIdValue,
        AckId = "ack-0001",
        CommandId = command.CommandId,
        CorrelationId = command.CorrelationId,
        VehicleId = command.VehicleId,
        Status = status,
        Accepted = accepted,
        ReasonCode = accepted ? "OK" : "REJECTED_POLICY",
        Detail = accepted ? "Command queued by authority gate." : "Rejected by safety gate.",
        ClockDomain = command.ClockDomain,
        EvaluatedUtc = SimTimeUtc.AddMilliseconds(25),
        RealWallClockUtc = null,
        AppliedTaskRevision = accepted ? 5 : 4,
        AppliedWorldRevision = 12,
        ActuationAuthorityGranted = authorityGranted
    };

    [Fact]
    public void GoldenVectorJson_AllV1ContractsDeserializeValidateAndRoundTripLosslessly()
    {
        // Golden wire JSON for TelemetryEnvelopeV1 wrapping VehicleMotionV1.
        const string envelopeGoldenJson = """
        {
          "schemaVersion": 1,
          "schemaId": "hydronom.telemetry_envelope.v1",
          "messageId": "msg-golden-01",
          "vehicleId": "hydronom-uuv-main",
          "sequence": 7,
          "provenance": {
            "schemaVersion": 1,
            "schemaId": "hydronom.domain_provenance.v1",
            "sourceDomain": "SimulationEstimated",
            "clockDomain": "Simulation",
            "isSimulated": true,
            "isReplay": false,
            "sourceSystem": "hydronom-runtime"
          },
          "domainTimestampUtc": "2026-06-15T10:00:00Z",
          "realWallClockUtc": null,
          "simulationElapsedSeconds": 12.5,
          "payloadSchemaId": "hydronom.vehicle_motion.v1",
          "payloadSchemaVersion": 1,
          "payload": {
            "schemaVersion": 1,
            "schemaId": "hydronom.vehicle_motion.v1",
            "vehicleId": "hydronom-uuv-main",
            "provenance": {
              "schemaVersion": 1,
              "schemaId": "hydronom.domain_provenance.v1",
              "sourceDomain": "SimulationEstimated",
              "clockDomain": "Simulation",
              "isSimulated": true,
              "isReplay": false,
              "sourceSystem": "hydronom-runtime"
            },
            "sampleTimestampUtc": "2026-06-15T10:00:00Z",
            "realWallClockUtc": null,
            "referenceFrameId": "map",
            "bodyFrameId": "base_link",
            "referenceConvention": "ENU",
            "bodyConvention": "FLU",
            "positionUnit": "m",
            "linearVelocityUnit": "m/s",
            "angularVelocityUnit": "rad/s",
            "positionM": { "x": 12.5, "y": -4.2, "z": -1.5 },
            "orientation": { "w": 1.0, "x": 0.0, "y": 0.0, "z": 0.0 },
            "linearVelocityMps": { "x": 1.1, "y": 0.0, "z": -0.05 },
            "angularVelocityRadPerSec": { "x": 0.0, "y": 0.0, "z": 0.12 },
            "depthMeters": 1.5,
            "confidence": 0.94
          }
        }
        """;

        var envelope = JsonSerializer.Deserialize<TelemetryEnvelopeV1>(envelopeGoldenJson, HydronomContractJson.DefaultOptions);
        Assert.NotNull(envelope);
        Assert.True(envelope!.IsValid());
        Assert.True(envelope.TryUnwrap<VehicleMotionV1>(out var unwrappedMotion));
        Assert.NotNull(unwrappedMotion);
        Assert.True(unwrappedMotion!.IsValid());
        Assert.Equal(12.5, unwrappedMotion.PositionM.X, 12);

        // Golden wire JSON for OperatorCommandV1 + CommandAckV1.
        const string commandGoldenJson = """
        {
          "schemaVersion": 1,
          "schemaId": "hydronom.operator_command.v1",
          "commandId": "cmd-golden-1",
          "correlationId": "corr-golden-1",
          "vehicleId": "hydronom-uuv-main",
          "issuerId": "operator-1",
          "issuerRole": "Operator",
          "kind": "EmergencyStop",
          "clockDomain": "RealUtc",
          "issuedUtc": "2026-12-27T19:00:00Z",
          "expiresUtc": "2026-12-27T19:00:10Z",
          "realWallClockUtc": "2026-12-27T19:00:00Z",
          "reason": "Safety stop"
        }
        """;

        var cmd = JsonSerializer.Deserialize<OperatorCommandV1>(commandGoldenJson, HydronomContractJson.DefaultOptions);
        Assert.NotNull(cmd);
        Assert.True(cmd!.IsValid());
        Assert.Equal(OperatorCommandKindV1.EmergencyStop, cmd.Kind);

        // Round-trip all remaining V1 contracts through JSON.
        var fusion = CreateValidFusionSummary();
        Assert.True(fusion.IsValid());
        var fusionRt = RoundTrip(fusion);
        Assert.True(fusionRt.IsValid());
        Assert.Equal(fusion.VerticalVelocity.PreviousObservation!.SampleId, fusionRt.VerticalVelocity.PreviousObservation!.SampleId);

        var actuator = CreateValidActuatorStatus();
        Assert.True(actuator.IsValid());
        var actuatorRt = RoundTrip(actuator);
        Assert.True(actuatorRt.IsValid());
        Assert.Single(actuatorRt.Channels);

        var mission = CreateValidMissionWorldSummary();
        Assert.True(mission.IsValid());
        var missionRt = RoundTrip(mission);
        Assert.True(missionRt.IsValid());
        Assert.Equal(2, missionRt.RoutePoints.Count);

        var wpCmd = CreateValidWaypointCommand();
        var ack = CreateValidCommandAck(wpCmd, accepted: true, CommandAckStatusV1.Accepted, authorityGranted: true);
        Assert.True(wpCmd.IsValid());
        Assert.True(ack.IsValid());
        Assert.True(ack.MatchesCommand(wpCmd));
        var ackRt = RoundTrip(ack);
        Assert.True(ackRt.IsValid());
        Assert.True(ackRt.MatchesCommand(RoundTrip(wpCmd)));

        // TelemetryEnvelopeV1.Wrap helper round-trip.
        var wrapped = TelemetryEnvelopeV1.Wrap(
            messageId: "msg-wrap-01",
            vehicleId: "hydronom-uuv-main",
            sequence: 1,
            provenance: CreateSimTruthProvenance(),
            domainTimestampUtc: SimTimeUtc,
            payloadSchemaId: SensorFusionSummaryV1.SchemaIdValue,
            payloadSchemaVersion: SensorFusionSummaryV1.Version,
            payload: fusion,
            realWallClockUtc: null,
            simulationElapsedSeconds: 0.5);
        Assert.True(wrapped.IsValid());
        var wrappedRt = RoundTrip(wrapped);
        Assert.True(wrappedRt.IsValid());
        Assert.True(wrappedRt.TryUnwrap<SensorFusionSummaryV1>(out var fusionUnwrapped));
        Assert.True(fusionUnwrapped!.IsValid());
    }

    [Fact]
    public void RuntimeStatusV1_RemainsBackwardsCompatibleWithExistingWirePayloads()
    {
        const string legacyStatusJson = """
        {
          "schemaVersion": 1,
          "observedUtc": "2026-12-16T00:00:00Z",
          "runtimeConnected": true,
          "lastIngressUtc": "2026-12-15T23:59:59Z",
          "lastVehicleTelemetryUtc": "2026-12-15T23:59:58Z",
          "observedVehicleId": "hydronom-uuv-main",
          "receivedMessages": 12,
          "runtimeSensorHealthy": true,
          "lastRuntimeSensorObservationUtc": "2026-12-15T23:59:59Z",
          "futureOptionalFieldIgnored": "v1-forward-compat"
        }
        """;

        var status = JsonSerializer.Deserialize<RuntimeStatusV1>(legacyStatusJson, HydronomContractJson.DefaultOptions);
        Assert.NotNull(status);
        Assert.True(status!.IsValid());
        Assert.Equal("hydronom-uuv-main", status.ObservedVehicleId);
        Assert.Equal(12, status.ReceivedMessages);
    }

    [Fact]
    public void InvalidVersionsSchemaIdsAndMissingRequiredFields_AreRejected()
    {
        Assert.False((CreateSimEstimatedProvenance() with { SchemaVersion = 2 }).IsValid());
        Assert.False((CreateSimEstimatedProvenance() with { SchemaId = "wrong.schema" }).IsValid());
        Assert.False((CreateValidMotion() with { SchemaVersion = 0 }).IsValid());
        Assert.False((CreateValidMotion() with { SchemaId = "hydronom.vehicle_motion.v2" }).IsValid());
        Assert.False((CreateValidFusionSummary() with { SchemaVersion = 2 }).IsValid());
        Assert.False((CreateValidActuatorStatus() with { SchemaVersion = 99 }).IsValid());
        Assert.False((CreateValidMissionWorldSummary() with { SchemaVersion = 0 }).IsValid());
        Assert.False((CreateValidWaypointCommand() with { SchemaVersion = 2 }).IsValid());

        var cmd = CreateValidWaypointCommand();
        var ack = CreateValidCommandAck(cmd, accepted: true, CommandAckStatusV1.Accepted, authorityGranted: true);
        Assert.False((ack with { SchemaVersion = 2 }).IsValid());
        Assert.False((ack with { SchemaId = "bad" }).IsValid());

        // Missing required JSON fields must throw JsonException.
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<VehicleMotionV1>("{}", HydronomContractJson.DefaultOptions));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<OperatorCommandV1>("{}", HydronomContractJson.DefaultOptions));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CommandAckV1>("{}", HydronomContractJson.DefaultOptions));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<TelemetryEnvelopeV1>("{}", HydronomContractJson.DefaultOptions));
    }

    [Fact]
    public void DomainProvenanceAndUtcVsSimulationTimeSeparation_AreStrictlyEnforced()
    {
        Assert.True(CreatePhysicalProvenance().IsValid());
        Assert.True(CreateSimTruthProvenance().IsValid());
        Assert.True(CreateSimEstimatedProvenance().IsValid());
        Assert.True(CreateReplayProvenance().IsValid());

        // Physical cannot be simulated, cannot use Simulation clock, and cannot carry TruthTraceId.
        Assert.False((CreatePhysicalProvenance() with { IsSimulated = true }).IsValid());
        Assert.False((CreatePhysicalProvenance() with { ClockDomain = ClockDomainV1.Simulation }).IsValid());
        Assert.False((CreatePhysicalProvenance() with { TruthTraceId = "truth-leak" }).IsValid());

        // SimulationTruth requires TruthTraceId and Simulation clock.
        Assert.False((CreateSimTruthProvenance() with { TruthTraceId = null }).IsValid());
        Assert.False((CreateSimTruthProvenance() with { ClockDomain = ClockDomainV1.RealUtc }).IsValid());

        // Replay requires ReplayRunId and Replay clock.
        Assert.False((CreateReplayProvenance() with { ReplayRunId = null }).IsValid());
        Assert.False((CreateReplayProvenance() with { IsReplay = false }).IsValid());

        // Simulation motion contract MUST NOT carry RealWallClockUtc.
        Assert.False((CreateValidMotion() with { RealWallClockUtc = RealTimeUtc }).IsValid());

        // Physical motion contract MUST carry RealWallClockUtc == SampleTimestampUtc and zero UTC offset.
        var physicalMotion = CreateValidMotion() with
        {
            Provenance = CreatePhysicalProvenance(),
            SampleTimestampUtc = RealTimeUtc,
            RealWallClockUtc = RealTimeUtc
        };
        Assert.True(physicalMotion.IsValid());
        Assert.False((physicalMotion with { RealWallClockUtc = null }).IsValid());
        Assert.False((physicalMotion with { RealWallClockUtc = RealTimeUtc.AddSeconds(1) }).IsValid());
        Assert.False((physicalMotion with
        {
            SampleTimestampUtc = new DateTimeOffset(2026, 12, 27, 22, 0, 0, TimeSpan.FromHours(3)),
            RealWallClockUtc = new DateTimeOffset(2026, 12, 27, 22, 0, 0, TimeSpan.FromHours(3))
        }).IsValid());

        // Envelope in Simulation domain must have SimulationElapsedSeconds and null RealWallClockUtc.
        var validEnv = TelemetryEnvelopeV1.Wrap(
            "msg-1", "hydronom-uuv-main", 0, CreateSimEstimatedProvenance(), SimTimeUtc,
            VehicleMotionV1.SchemaIdValue, VehicleMotionV1.Version, CreateValidMotion(),
            realWallClockUtc: null, simulationElapsedSeconds: 1.0);
        Assert.True(validEnv.IsValid());
        Assert.False((validEnv with { RealWallClockUtc = RealTimeUtc }).IsValid());
        Assert.False((validEnv with { SimulationElapsedSeconds = null }).IsValid());
        Assert.False((validEnv with { SimulationElapsedSeconds = -0.1 }).IsValid());
    }

    [Fact]
    public void CoordinateFramesConventionsAndSiUnits_AreStrictlyValidated()
    {
        var motion = CreateValidMotion();

        // Incompatible ENU + FRD or NED + FLU rejected.
        Assert.False((motion with { BodyConvention = "FRD" }).IsValid());
        Assert.False((motion with { ReferenceConvention = "NED", BodyConvention = "FLU" }).IsValid());
        Assert.True((motion with { ReferenceConvention = "NED", BodyConvention = "FRD" }).IsValid());

        // Invalid frames or identical reference/body frames rejected.
        Assert.False((motion with { ReferenceFrameId = "/map" }).IsValid());
        Assert.False((motion with { BodyFrameId = "../bad" }).IsValid());
        Assert.False((motion with { BodyFrameId = "map" }).IsValid());

        // Non-SI units rejected.
        Assert.False((motion with { PositionUnit = "cm" }).IsValid());
        Assert.False((motion with { LinearVelocityUnit = "kn" }).IsValid());
        Assert.False((motion with { AngularVelocityUnit = "deg/s" }).IsValid());

        // Non-unit quaternion and non-finite vectors rejected.
        Assert.False((motion with { Orientation = new QuaternionV1(2.0, 0.0, 0.0, 0.0) }).IsValid());
        Assert.False((motion with { PositionM = new Vector3SiV1(double.NaN, 0.0, 0.0) }).IsValid());

        // Actuator SI unit and saturation consistency checks.
        var act = CreateValidActuatorStatus();
        Assert.False((act with { ForceUnit = "lbf" }).IsValid());
        Assert.False((act with { TorqueUnit = "ft*lb" }).IsValid());
        var saturatedChannel = act.Channels[0] with { IsSaturated = true };
        Assert.False((act with { AnySaturated = false, Channels = new[] { saturatedChannel } }).IsValid());
        Assert.True((act with { AnySaturated = true, Channels = new[] { saturatedChannel } }).IsValid());
        // Duplicate actuator channel IDs rejected.
        Assert.False((act with { Channels = new[] { act.Channels[0], act.Channels[0] } }).IsValid());
    }

    [Fact]
    public void OperatorCommandAndAck_EnforceCorrelationExpirationPayloadAndNonAuthoritySemantics()
    {
        var cmd = CreateValidWaypointCommand();
        Assert.True(cmd.IsValid());
        Assert.False(cmd.IsExpiredAt(SimTimeUtc));
        Assert.False(cmd.IsExpiredAt(SimTimeUtc.AddSeconds(29)));
        Assert.True(cmd.IsExpiredAt(SimTimeUtc.AddSeconds(30)));
        Assert.True(cmd.IsExpiredAt(SimTimeUtc.AddMilliseconds(-1)));

        // Missing IDs, invalid TTL, or missing required payload for kind rejected.
        Assert.False((cmd with { CommandId = "" }).IsValid());
        Assert.False((cmd with { CorrelationId = " " }).IsValid());
        Assert.False((cmd with { VehicleId = "UNKNOWN" }).IsValid());
        Assert.False((cmd with { ExpiresUtc = cmd.IssuedUtc }).IsValid());
        Assert.False((cmd with { ExpiresUtc = cmd.IssuedUtc.AddDays(2) }).IsValid());
        Assert.False((cmd with { TargetPositionM = null }).IsValid());
        Assert.False((cmd with { Convention = "FLU" }).IsValid()); // Waypoint requires world convention (ENU/NED).

        // Manual wrench requires body convention + finite force/torque.
        var wrenchCmd = cmd with
        {
            Kind = OperatorCommandKindV1.SetManualWrench,
            FrameId = "base_link",
            Convention = "FLU",
            TargetPositionM = null,
            RequestedForceN = new Vector3SiV1(5.0, 0.0, 0.0),
            RequestedTorqueNm = new Vector3SiV1(0.0, 0.0, 0.5)
        };
        Assert.True(wrenchCmd.IsValid());
        Assert.False((wrenchCmd with { RequestedTorqueNm = null }).IsValid());
        Assert.False((wrenchCmd with { RequestedForceN = new Vector3SiV1(double.PositiveInfinity, 0, 0) }).IsValid());

        // Ack accept/reject consistency and actuation authority guard.
        var rejectedAck = CreateValidCommandAck(cmd, accepted: false, CommandAckStatusV1.RejectedSafetyConstraint, authorityGranted: false);
        Assert.True(rejectedAck.IsValid());
        Assert.True(rejectedAck.MatchesCommand(cmd));

        // Rejected command MUST NEVER claim ActuationAuthorityGranted = true.
        Assert.False((rejectedAck with { ActuationAuthorityGranted = true }).IsValid());
        // Mismatched Accepted flag vs Status MUST be rejected.
        Assert.False((rejectedAck with { Accepted = true }).IsValid());
        Assert.False(CreateValidCommandAck(cmd, accepted: false, CommandAckStatusV1.Accepted, authorityGranted: false).IsValid());

        // Correlation mismatch detected.
        Assert.False((rejectedAck with { CorrelationId = "other-corr" }).MatchesCommand(cmd));
    }

    private static T RoundTrip<T>(T value)
    {
        var json = JsonSerializer.Serialize(value, HydronomContractJson.DefaultOptions);
        var deserialized = JsonSerializer.Deserialize<T>(json, HydronomContractJson.DefaultOptions);
        Assert.NotNull(deserialized);
        return deserialized!;
    }
}
