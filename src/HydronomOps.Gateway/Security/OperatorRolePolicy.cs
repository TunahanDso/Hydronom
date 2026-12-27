using System;
using System.Security.Claims;
using Hydronom.Contracts;

namespace HydronomOps.Gateway.Security;

/// <summary>
/// Gateway RBAC roles aligned 1:1 with Hydronom.Core.Security.OperatorRole (HYD-F07-01):
/// - Observer (0): read-only telemetry and status
/// - Operator (1): mission, mode, arm/disarm, emergency stop
/// - SafetyOfficer (2): ClearEmergencyStop, audit inspection, safety overrides
/// - Admin (3): profile/key administration (still subject to local autonomy safety vetoes!)
/// </summary>
public enum GatewayOperatorRole
{
    Observer = 0,
    Operator = 1,
    SafetyOfficer = 2,
    Admin = 3
}

public static class OperatorRolePolicy
{
    public const string SchemeName = "HydronomBearer";
    public const string RoleClaimType = "hydronom_role";
    public const string TokenIdClaimType = "jti";

    public const string RequireObserverPolicy = "Hydronom.RequireObserver";
    public const string RequireOperatorPolicy = "Hydronom.RequireOperator";
    public const string RequireSafetyOfficerPolicy = "Hydronom.RequireSafetyOfficer";
    public const string RequireAdminPolicy = "Hydronom.RequireAdmin";

    public static bool TryParseRole(string? roleName, out GatewayOperatorRole role)
    {
        if (string.IsNullOrWhiteSpace(roleName))
        {
            role = default;
            return false;
        }

        return Enum.TryParse(roleName.Trim(), ignoreCase: true, out role) && Enum.IsDefined(role);
    }

    public static bool TryGetPrincipalRole(ClaimsPrincipal? principal, out GatewayOperatorRole role)
    {
        role = default;
        if (principal?.Identity?.IsAuthenticated != true)
            return false;

        var claimValue = principal.FindFirst(RoleClaimType)?.Value
            ?? principal.FindFirst(ClaimTypes.Role)?.Value;

        return TryParseRole(claimValue, out role);
    }

    public static bool HasAtLeastRole(ClaimsPrincipal? principal, GatewayOperatorRole minimumRole)
        => TryGetPrincipalRole(principal, out var actual) && actual >= minimumRole;

    public static GatewayOperatorRole GetMinimumRoleForCommand(OperatorCommandKindV1 kind) => kind switch
    {
        OperatorCommandKindV1.ClearEmergencyStop => GatewayOperatorRole.SafetyOfficer,
        OperatorCommandKindV1.EmergencyStop => GatewayOperatorRole.Operator,
        OperatorCommandKindV1.Arm => GatewayOperatorRole.Operator,
        OperatorCommandKindV1.Disarm => GatewayOperatorRole.Operator,
        OperatorCommandKindV1.StartMission => GatewayOperatorRole.Operator,
        OperatorCommandKindV1.PauseMission => GatewayOperatorRole.Operator,
        OperatorCommandKindV1.ResumeMission => GatewayOperatorRole.Operator,
        OperatorCommandKindV1.AbortMission => GatewayOperatorRole.Operator,
        OperatorCommandKindV1.SetMode => GatewayOperatorRole.Operator,
        OperatorCommandKindV1.SetTargetWaypoint => GatewayOperatorRole.Operator,
        OperatorCommandKindV1.SetManualWrench => GatewayOperatorRole.Operator,
        _ => GatewayOperatorRole.Admin
    };

    public static bool IsSubjectToLocalAutonomyVeto(OperatorCommandKindV1 kind) => kind switch
    {
        OperatorCommandKindV1.StartMission => true,
        OperatorCommandKindV1.ResumeMission => true,
        OperatorCommandKindV1.SetMode => true,
        OperatorCommandKindV1.Arm => true,
        OperatorCommandKindV1.ClearEmergencyStop => true,
        OperatorCommandKindV1.SetTargetWaypoint => true,
        OperatorCommandKindV1.SetManualWrench => true,
        _ => false
    };
}
