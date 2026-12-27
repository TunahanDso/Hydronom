using System;
using System.Collections.Generic;
using System.Linq;

namespace Hydronom.Core.Security
{
    public enum OperatorRole
    {
        Observer = 0,
        Operator = 1,
        SafetyOfficer = 2,
        Admin = 3
    }

    public enum NetworkTrustZone
    {
        LoopbackReadOnly = 0,
        LoopbackCommand = 1,
        PrivateLan = 2,
        RemoteUntrusted = 3
    }

    public enum ProtectedOperationKind
    {
        ReadStatus = 0,
        ReadTelemetry = 1,
        StartOrStopMission = 2,
        ChangeControlMode = 3,
        ArmVehicle = 4,
        DisarmVehicle = 5,
        TriggerEmergencyStop = 6,
        ClearEmergencyStop = 7,
        ModifyVehicleProfile = 8,
        ManageUsersOrKeys = 9
    }

    public sealed record SecurityPrincipal(
        string SubjectId,
        OperatorRole Role,
        bool IsAuthenticated,
        DateTime? TokenExpiresUtc,
        bool IsRevoked = false);

    public sealed record EndpointSecurityRequirement(
        string EndpointPattern,
        string Surface,
        ProtectedOperationKind Operation,
        OperatorRole MinimumRole,
        bool RequiresAuthentication,
        bool RequiresTlsOutsideLoopback,
        bool RequiresAuditLog,
        bool RequiresSingleOperatorLease,
        bool SubjectToLocalAutonomyVeto);

    public sealed record SecurityAuthorizationDecision(
        bool Permitted,
        ProtectedOperationKind Operation,
        OperatorRole? CallerRole,
        string ReasonCode,
        bool RequiresAuditLog,
        bool LocalAutonomyVetoStillApplies);

    /// <summary>
    /// Authoritative cybersecurity vs autonomy-safety policy contract (HYD-F07-01).
    ///
    /// Core invariant:
    /// - Cybersecurity authentication/authorization gates WHO may submit a request.
    /// - Autonomy safety (SafetyLimiter, MissionObservabilityGate, HydRust local veto) gates
    ///   WHETHER physical/simulated motion is safe. Even an authenticated Admin CANNOT disable
    ///   or override local autonomy safety vetoes via an auth role.
    /// </summary>
    public static class SecurityAuthorityPolicy
    {
        public static IReadOnlyList<EndpointSecurityRequirement> EndpointMatrix { get; } = new[]
        {
            new EndpointSecurityRequirement("GET /api/v1/runtime/status", "Gateway", ProtectedOperationKind.ReadStatus, OperatorRole.Observer, false, true, false, false, false),
            new EndpointSecurityRequirement("GET /api/v1/telemetry/*", "Gateway", ProtectedOperationKind.ReadTelemetry, OperatorRole.Observer, false, true, false, false, false),
            new EndpointSecurityRequirement("WS /ws/telemetry", "Gateway", ProtectedOperationKind.ReadTelemetry, OperatorRole.Observer, false, true, false, false, false),
            new EndpointSecurityRequirement("POST /api/v1/missions/*", "Gateway", ProtectedOperationKind.StartOrStopMission, OperatorRole.Operator, true, true, true, true, true),
            new EndpointSecurityRequirement("POST /api/v1/commands/mode", "Gateway", ProtectedOperationKind.ChangeControlMode, OperatorRole.Operator, true, true, true, true, true),
            new EndpointSecurityRequirement("POST /api/v1/commands/arm", "Gateway", ProtectedOperationKind.ArmVehicle, OperatorRole.Operator, true, true, true, true, true),
            new EndpointSecurityRequirement("POST /api/v1/commands/disarm", "Gateway", ProtectedOperationKind.DisarmVehicle, OperatorRole.Operator, true, true, true, false, false),
            new EndpointSecurityRequirement("POST /api/v1/safety/estop", "Gateway", ProtectedOperationKind.TriggerEmergencyStop, OperatorRole.Operator, true, true, true, false, false),
            new EndpointSecurityRequirement("POST /api/v1/safety/clear-estop", "Gateway", ProtectedOperationKind.ClearEmergencyStop, OperatorRole.SafetyOfficer, true, true, true, true, true),
            new EndpointSecurityRequirement("PUT /api/v1/profiles/*", "Gateway", ProtectedOperationKind.ModifyVehicleProfile, OperatorRole.Admin, true, true, true, true, true),
            new EndpointSecurityRequirement("POST /api/v1/admin/keys/*", "Gateway", ProtectedOperationKind.ManageUsersOrKeys, OperatorRole.Admin, true, true, true, false, false),
            new EndpointSecurityRequirement("TCP :5055 RuntimeTelemetryStream", "Runtime", ProtectedOperationKind.ReadTelemetry, OperatorRole.Observer, false, true, false, false, false),
            new EndpointSecurityRequirement("TCP :5060 CommandServer", "Runtime", ProtectedOperationKind.StartOrStopMission, OperatorRole.Operator, true, true, true, true, true),
            new EndpointSecurityRequirement("HydroLink MotionTargetChannel", "HydroLink", ProtectedOperationKind.StartOrStopMission, OperatorRole.Operator, true, true, true, true, true)
        };

        public static OperatorRole GetMinimumRole(ProtectedOperationKind operation) => operation switch
        {
            ProtectedOperationKind.ReadStatus => OperatorRole.Observer,
            ProtectedOperationKind.ReadTelemetry => OperatorRole.Observer,
            ProtectedOperationKind.StartOrStopMission => OperatorRole.Operator,
            ProtectedOperationKind.ChangeControlMode => OperatorRole.Operator,
            ProtectedOperationKind.ArmVehicle => OperatorRole.Operator,
            ProtectedOperationKind.DisarmVehicle => OperatorRole.Operator,
            ProtectedOperationKind.TriggerEmergencyStop => OperatorRole.Operator,
            ProtectedOperationKind.ClearEmergencyStop => OperatorRole.SafetyOfficer,
            ProtectedOperationKind.ModifyVehicleProfile => OperatorRole.Admin,
            ProtectedOperationKind.ManageUsersOrKeys => OperatorRole.Admin,
            _ => throw new ArgumentOutOfRangeException(nameof(operation), $"Unsupported operation '{operation}'.")
        };

        public static bool IsSubjectToLocalAutonomyVeto(ProtectedOperationKind operation) => operation switch
        {
            ProtectedOperationKind.StartOrStopMission => true,
            ProtectedOperationKind.ChangeControlMode => true,
            ProtectedOperationKind.ArmVehicle => true,
            ProtectedOperationKind.ClearEmergencyStop => true,
            ProtectedOperationKind.ModifyVehicleProfile => true,
            _ => false
        };

        public static SecurityAuthorizationDecision Evaluate(
            SecurityPrincipal principal,
            ProtectedOperationKind operation,
            NetworkTrustZone networkZone,
            bool isTlsEncrypted,
            DateTime utcNow)
        {
            ArgumentNullException.ThrowIfNull(principal);
            if (utcNow == default || utcNow.Kind != DateTimeKind.Utc)
                throw new ArgumentException("utcNow must be a valid UTC timestamp.", nameof(utcNow));

            var minRole = GetMinimumRole(operation);
            var isReadOnly = operation is ProtectedOperationKind.ReadStatus or ProtectedOperationKind.ReadTelemetry;
            var requiresAudit = !isReadOnly;
            var vetoApplies = IsSubjectToLocalAutonomyVeto(operation);

            // Outside loopback, TLS encryption is mandatory for all traffic (read and command).
            if (networkZone is NetworkTrustZone.PrivateLan or NetworkTrustZone.RemoteUntrusted && !isTlsEncrypted)
            {
                return new SecurityAuthorizationDecision(
                    Permitted: false,
                    Operation: operation,
                    CallerRole: principal.IsAuthenticated ? principal.Role : null,
                    ReasonCode: "TLS_REQUIRED_OUTSIDE_LOOPBACK",
                    RequiresAuditLog: true,
                    LocalAutonomyVetoStillApplies: vetoApplies);
            }

            // Anonymous read-only is permitted ONLY in explicit LoopbackReadOnly development zone.
            var allowAnonymous = isReadOnly && networkZone == NetworkTrustZone.LoopbackReadOnly;
            if (!allowAnonymous)
            {
                if (!principal.IsAuthenticated || string.IsNullOrWhiteSpace(principal.SubjectId))
                {
                    return new SecurityAuthorizationDecision(
                        Permitted: false,
                        Operation: operation,
                        CallerRole: null,
                        ReasonCode: "AUTHENTICATION_REQUIRED",
                        RequiresAuditLog: true,
                        LocalAutonomyVetoStillApplies: vetoApplies);
                }

                if (principal.IsRevoked)
                {
                    return new SecurityAuthorizationDecision(
                        Permitted: false,
                        Operation: operation,
                        CallerRole: principal.Role,
                        ReasonCode: "CREDENTIAL_REVOKED",
                        RequiresAuditLog: true,
                        LocalAutonomyVetoStillApplies: vetoApplies);
                }

                if (!principal.TokenExpiresUtc.HasValue ||
                    principal.TokenExpiresUtc.Value.Kind != DateTimeKind.Utc ||
                    principal.TokenExpiresUtc.Value <= utcNow)
                {
                    return new SecurityAuthorizationDecision(
                        Permitted: false,
                        Operation: operation,
                        CallerRole: principal.Role,
                        ReasonCode: "CREDENTIAL_EXPIRED_OR_INVALID",
                        RequiresAuditLog: true,
                        LocalAutonomyVetoStillApplies: vetoApplies);
                }

                if (principal.Role < minRole)
                {
                    return new SecurityAuthorizationDecision(
                        Permitted: false,
                        Operation: operation,
                        CallerRole: principal.Role,
                        ReasonCode: $"INSUFFICIENT_ROLE:{principal.Role}<{minRole}",
                        RequiresAuditLog: true,
                        LocalAutonomyVetoStillApplies: vetoApplies);
                }
            }

            return new SecurityAuthorizationDecision(
                Permitted: true,
                Operation: operation,
                CallerRole: principal.IsAuthenticated ? principal.Role : OperatorRole.Observer,
                ReasonCode: "AUTHORIZED",
                RequiresAuditLog: requiresAudit,
                LocalAutonomyVetoStillApplies: vetoApplies);
        }

        public static EndpointSecurityRequirement? FindEndpoint(string endpointPattern) =>
            EndpointMatrix.FirstOrDefault(e =>
                string.Equals(e.EndpointPattern, endpointPattern, StringComparison.OrdinalIgnoreCase));
    }
}
