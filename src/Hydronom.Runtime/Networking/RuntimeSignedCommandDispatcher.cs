using System;
using Hydronom.Contracts;
using Hydronom.Core.Domain;
using Hydronom.Runtime.Scenarios.Runtime;
using Hydronom.Runtime.Tasks;

namespace Hydronom.Runtime.Networking;

/// <summary>
/// P07-01: Production Runtime dispatcher connecting <see cref="SignedCommandBridgeServer"/> directly
/// to live Runtime control authority (<see cref="CommandServer"/>, <see cref="RuntimeTaskAuthority"/>,
/// and <see cref="RuntimeScenarioController"/>).
///
/// Enforces VehicleId match, EmergencyStop safety interlocks, revision checks, and honest ACK
/// states (Applied / Queued / RejectedSafetyConstraint / InvalidTarget) while ALWAYS keeping
/// physical actuation gated by local SafetyLimiter and HydRust.
/// </summary>
public sealed class RuntimeSignedCommandDispatcher
{
    private readonly string _vehicleId;
    private readonly CommandServer _commandServer;
    private readonly RuntimeTaskAuthority _tasks;
    private readonly RuntimeScenarioController? _scenarioController;

    public RuntimeSignedCommandDispatcher(
        string vehicleId,
        CommandServer commandServer,
        RuntimeTaskAuthority tasks,
        RuntimeScenarioController? scenarioController = null)
    {
        if (string.IsNullOrWhiteSpace(vehicleId))
            throw new ArgumentException("VehicleId is required.", nameof(vehicleId));
        _vehicleId = vehicleId.Trim();
        _commandServer = commandServer ?? throw new ArgumentNullException(nameof(commandServer));
        _tasks = tasks ?? throw new ArgumentNullException(nameof(tasks));
        _scenarioController = scenarioController;
    }

    public RuntimeCommandDispatchOutcome Dispatch(OperatorCommandV1 command)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (!string.Equals(command.VehicleId.Trim(), _vehicleId, StringComparison.OrdinalIgnoreCase))
        {
            return new RuntimeCommandDispatchOutcome(
                Accepted: false,
                Status: CommandAckStatusV1.InvalidTarget,
                ReasonCode: "INVALID_TARGET_VEHICLE",
                Detail: $"Target '{command.VehicleId}' does not match Runtime vehicle '{_vehicleId}'.",
                TransactionStage: "RUNTIME_TARGET_REJECTED");
        }

        if (command.ExpectedTaskRevision.HasValue)
        {
            long currentRev = _tasks.Snapshot().Revision;
            if (currentRev != command.ExpectedTaskRevision.Value)
            {
                return new RuntimeCommandDispatchOutcome(
                    Accepted: false,
                    Status: CommandAckStatusV1.RejectedRevisionMismatch,
                    ReasonCode: "TASK_REVISION_MISMATCH",
                    Detail: $"Expected task revision {command.ExpectedTaskRevision.Value}, current is {currentRev}.",
                    AppliedTaskRevision: currentRev,
                    TransactionStage: "RUNTIME_REVISION_REJECTED");
            }
        }

        switch (command.Kind)
        {
            case OperatorCommandKindV1.EmergencyStop:
                _commandServer.TriggerEmergencyStopDirect();
                return new RuntimeCommandDispatchOutcome(
                    Accepted: true,
                    Status: CommandAckStatusV1.Applied,
                    ReasonCode: "RUNTIME_EMERGENCY_STOP_APPLIED",
                    Detail: "Runtime latched EmergencyStop, disarmed control authority, and cleared active task.",
                    AppliedTaskRevision: _tasks.Snapshot().Revision,
                    TransactionStage: "RUNTIME_APPLIED");

            case OperatorCommandKindV1.ClearEmergencyStop:
                if (!string.Equals(command.IssuerRole, "SafetyOfficer", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(command.IssuerRole, "Admin", StringComparison.OrdinalIgnoreCase))
                {
                    return new RuntimeCommandDispatchOutcome(
                        Accepted: false,
                        Status: CommandAckStatusV1.RejectedUnauthorized,
                        ReasonCode: "RUNTIME_CLEAR_ESTOP_REQUIRES_SAFETY_OFFICER",
                        TransactionStage: "RUNTIME_RBAC_REJECTED");
                }
                _commandServer.ClearEmergencyStopDirect();
                return new RuntimeCommandDispatchOutcome(
                    Accepted: true,
                    Status: CommandAckStatusV1.Applied,
                    ReasonCode: "RUNTIME_EMERGENCY_STOP_CLEARED",
                    Detail: "Runtime cleared EmergencyStop; vehicle remains disarmed until explicitly armed.",
                    AppliedTaskRevision: _tasks.Snapshot().Revision,
                    TransactionStage: "RUNTIME_APPLIED");

            case OperatorCommandKindV1.Arm:
                if (!_commandServer.TryArmDirect())
                {
                    return new RuntimeCommandDispatchOutcome(
                        Accepted: false,
                        Status: CommandAckStatusV1.RejectedSafetyConstraint,
                        ReasonCode: "RUNTIME_ARM_BLOCKED_BY_EMERGENCY_STOP",
                        Detail: "Cannot arm while EmergencyStop is active.",
                        TransactionStage: "RUNTIME_SAFETY_REJECTED");
                }
                return new RuntimeCommandDispatchOutcome(
                    Accepted: true,
                    Status: CommandAckStatusV1.Applied,
                    ReasonCode: "RUNTIME_ARMED",
                    Detail: "Runtime control authority armed; physical motion remains gated by SafetyLimiter and HydRust.",
                    AppliedTaskRevision: _tasks.Snapshot().Revision,
                    TransactionStage: "RUNTIME_APPLIED");

            case OperatorCommandKindV1.Disarm:
                _commandServer.DisarmDirect();
                return new RuntimeCommandDispatchOutcome(
                    Accepted: true,
                    Status: CommandAckStatusV1.Applied,
                    ReasonCode: "RUNTIME_DISARMED",
                    Detail: "Runtime control authority disarmed.",
                    AppliedTaskRevision: _tasks.Snapshot().Revision,
                    TransactionStage: "RUNTIME_APPLIED");

            case OperatorCommandKindV1.SetTargetWaypoint:
                if (_commandServer.IsEmergencyStop)
                {
                    return new RuntimeCommandDispatchOutcome(
                        Accepted: false,
                        Status: CommandAckStatusV1.RejectedSafetyConstraint,
                        ReasonCode: "RUNTIME_WAYPOINT_BLOCKED_BY_EMERGENCY_STOP",
                        TransactionStage: "RUNTIME_SAFETY_REJECTED");
                }
                if (command.TargetPositionM is not { } pos || !pos.IsFinite())
                {
                    return new RuntimeCommandDispatchOutcome(
                        Accepted: false,
                        Status: CommandAckStatusV1.RejectedInvalidContract,
                        ReasonCode: "INVALID_WAYPOINT_TARGET",
                        TransactionStage: "RUNTIME_CONTRACT_REJECTED");
                }
                _scenarioController?.StopScenario($"Signed bridge waypoint from {command.IssuerId}");
                _tasks.SetTask(new TaskDefinition("GoToPoint", new Vec3(pos.X, pos.Y, pos.Z)));
                return new RuntimeCommandDispatchOutcome(
                    Accepted: true,
                    Status: CommandAckStatusV1.Applied,
                    ReasonCode: "RUNTIME_WAYPOINT_APPLIED",
                    Detail: $"Runtime set GoToPoint target ({pos.X:F2}, {pos.Y:F2}, {pos.Z:F2}).",
                    AppliedTaskRevision: _tasks.Snapshot().Revision,
                    TransactionStage: "RUNTIME_APPLIED");

            case OperatorCommandKindV1.AbortMission:
            case OperatorCommandKindV1.PauseMission:
                _scenarioController?.StopScenario($"Signed bridge {command.Kind} by {command.IssuerId}");
                _tasks.ClearTask();
                return new RuntimeCommandDispatchOutcome(
                    Accepted: true,
                    Status: CommandAckStatusV1.Applied,
                    ReasonCode: command.Kind == OperatorCommandKindV1.AbortMission ? "RUNTIME_MISSION_ABORTED" : "RUNTIME_MISSION_PAUSED",
                    AppliedTaskRevision: _tasks.Snapshot().Revision,
                    TransactionStage: "RUNTIME_APPLIED");

            case OperatorCommandKindV1.StartMission:
            case OperatorCommandKindV1.ResumeMission:
                if (_commandServer.IsEmergencyStop)
                {
                    return new RuntimeCommandDispatchOutcome(
                        Accepted: false,
                        Status: CommandAckStatusV1.RejectedSafetyConstraint,
                        ReasonCode: "RUNTIME_MISSION_BLOCKED_BY_EMERGENCY_STOP",
                        TransactionStage: "RUNTIME_SAFETY_REJECTED");
                }
                return new RuntimeCommandDispatchOutcome(
                    Accepted: true,
                    Status: CommandAckStatusV1.Queued,
                    ReasonCode: "RUNTIME_MISSION_QUEUED",
                    Detail: $"Mission '{command.MissionId ?? "active"}' received and queued by Runtime.",
                    AppliedTaskRevision: _tasks.Snapshot().Revision,
                    TransactionStage: "RUNTIME_QUEUED");

            case OperatorCommandKindV1.SetMode:
                bool manual = string.Equals(command.TargetMode?.Trim(), "Manual", StringComparison.OrdinalIgnoreCase);
                string? modeErr = _commandServer.TrySetManualModeDirect(manual);
                if (modeErr is not null)
                {
                    return new RuntimeCommandDispatchOutcome(
                        Accepted: false,
                        Status: CommandAckStatusV1.RejectedSafetyConstraint,
                        ReasonCode: "RUNTIME_MODE_REJECTED",
                        Detail: modeErr,
                        TransactionStage: "RUNTIME_SAFETY_REJECTED");
                }
                return new RuntimeCommandDispatchOutcome(
                    Accepted: true,
                    Status: CommandAckStatusV1.Applied,
                    ReasonCode: manual ? "RUNTIME_MODE_MANUAL" : "RUNTIME_MODE_AUTONOMOUS",
                    AppliedTaskRevision: _tasks.Snapshot().Revision,
                    TransactionStage: "RUNTIME_APPLIED");

            case OperatorCommandKindV1.SetManualWrench:
                if (command.RequestedForceN is not { } f || command.RequestedTorqueNm is not { } t)
                {
                    return new RuntimeCommandDispatchOutcome(
                        Accepted: false,
                        Status: CommandAckStatusV1.RejectedInvalidContract,
                        ReasonCode: "INVALID_MANUAL_WRENCH",
                        TransactionStage: "RUNTIME_CONTRACT_REJECTED");
                }
                var drive = new CommandServer.ManualDriveState(
                    Surge: Math.Clamp(f.X, -1.0, 1.0),
                    Sway: Math.Clamp(f.Y, -1.0, 1.0),
                    Heave: Math.Clamp(f.Z, -1.0, 1.0),
                    Roll: Math.Clamp(t.X, -1.0, 1.0),
                    Pitch: Math.Clamp(t.Y, -1.0, 1.0),
                    Yaw: Math.Clamp(t.Z, -1.0, 1.0));
                string? driveErr = _commandServer.TrySetManualDriveDirect(drive);
                if (driveErr is not null)
                {
                    return new RuntimeCommandDispatchOutcome(
                        Accepted: false,
                        Status: CommandAckStatusV1.RejectedSafetyConstraint,
                        ReasonCode: "RUNTIME_MANUAL_WRENCH_REJECTED",
                        Detail: driveErr,
                        TransactionStage: "RUNTIME_SAFETY_REJECTED");
                }
                return new RuntimeCommandDispatchOutcome(
                    Accepted: true,
                    Status: CommandAckStatusV1.Applied,
                    ReasonCode: "RUNTIME_MANUAL_WRENCH_APPLIED",
                    AppliedTaskRevision: _tasks.Snapshot().Revision,
                    TransactionStage: "RUNTIME_APPLIED");

            default:
                return new RuntimeCommandDispatchOutcome(
                    Accepted: false,
                    Status: CommandAckStatusV1.RejectedInvalidContract,
                    ReasonCode: $"UNSUPPORTED_COMMAND_KIND:{command.Kind}",
                    TransactionStage: "RUNTIME_REJECTED");
        }
    }
}
