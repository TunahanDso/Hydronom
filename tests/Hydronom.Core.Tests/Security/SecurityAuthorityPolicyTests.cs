using Hydronom.Core.Security;
using Xunit;

namespace Hydronom.Core.Tests.Security;

public sealed class SecurityAuthorityPolicyTests
{
    private static readonly DateTime NowUtc = new(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime ValidExpiryUtc = NowUtc.AddMinutes(30);

    [Fact]
    public void Observer_CanReadStatusOnEncryptedLan_ButCannotIssueAnyCommand()
    {
        var observer = new SecurityPrincipal("obs-1", OperatorRole.Observer, IsAuthenticated: true, ValidExpiryUtc);

        var readDecision = SecurityAuthorityPolicy.Evaluate(
            observer, ProtectedOperationKind.ReadStatus, NetworkTrustZone.PrivateLan, isTlsEncrypted: true, NowUtc);
        Assert.True(readDecision.Permitted);

        foreach (var op in new[]
        {
            ProtectedOperationKind.StartOrStopMission,
            ProtectedOperationKind.ArmVehicle,
            ProtectedOperationKind.DisarmVehicle,
            ProtectedOperationKind.TriggerEmergencyStop,
            ProtectedOperationKind.ClearEmergencyStop,
            ProtectedOperationKind.ManageUsersOrKeys
        })
        {
            var denied = SecurityAuthorityPolicy.Evaluate(
                observer, op, NetworkTrustZone.LoopbackCommand, isTlsEncrypted: true, NowUtc);
            Assert.False(denied.Permitted, $"Observer must be denied for {op}.");
            Assert.StartsWith("INSUFFICIENT_ROLE:", denied.ReasonCode, StringComparison.Ordinal);
            Assert.True(denied.RequiresAuditLog);
        }
    }

    [Fact]
    public void Operator_CanRunMissionAndTriggerEstop_ButCannotClearEstopOrManageKeys()
    {
        var op = new SecurityPrincipal("op-1", OperatorRole.Operator, IsAuthenticated: true, ValidExpiryUtc);

        var mission = SecurityAuthorityPolicy.Evaluate(
            op, ProtectedOperationKind.StartOrStopMission, NetworkTrustZone.PrivateLan, isTlsEncrypted: true, NowUtc);
        Assert.True(mission.Permitted);
        Assert.True(mission.RequiresAuditLog);
        Assert.True(mission.LocalAutonomyVetoStillApplies);

        var estop = SecurityAuthorityPolicy.Evaluate(
            op, ProtectedOperationKind.TriggerEmergencyStop, NetworkTrustZone.PrivateLan, isTlsEncrypted: true, NowUtc);
        Assert.True(estop.Permitted);

        var clearDenied = SecurityAuthorityPolicy.Evaluate(
            op, ProtectedOperationKind.ClearEmergencyStop, NetworkTrustZone.PrivateLan, isTlsEncrypted: true, NowUtc);
        Assert.False(clearDenied.Permitted);
        Assert.StartsWith("INSUFFICIENT_ROLE:", clearDenied.ReasonCode, StringComparison.Ordinal);

        var safetyOfficer = new SecurityPrincipal("so-1", OperatorRole.SafetyOfficer, IsAuthenticated: true, ValidExpiryUtc);
        var clearAllowed = SecurityAuthorityPolicy.Evaluate(
            safetyOfficer, ProtectedOperationKind.ClearEmergencyStop, NetworkTrustZone.PrivateLan, isTlsEncrypted: true, NowUtc);
        Assert.True(clearAllowed.Permitted);
        Assert.True(clearAllowed.LocalAutonomyVetoStillApplies);
    }

    [Fact]
    public void UnencryptedLan_ExpiredToken_RevokedToken_AndAnonymousCommand_AreAllRejected()
    {
        var admin = new SecurityPrincipal("admin-1", OperatorRole.Admin, IsAuthenticated: true, ValidExpiryUtc);

        // Plaintext LAN/Remote is always rejected even for Admin.
        var noTls = SecurityAuthorityPolicy.Evaluate(
            admin, ProtectedOperationKind.ReadStatus, NetworkTrustZone.PrivateLan, isTlsEncrypted: false, NowUtc);
        Assert.False(noTls.Permitted);
        Assert.Equal("TLS_REQUIRED_OUTSIDE_LOOPBACK", noTls.ReasonCode);

        // Expired token rejected.
        var expired = new SecurityPrincipal("admin-1", OperatorRole.Admin, IsAuthenticated: true, NowUtc.AddSeconds(-1));
        var expiredDecision = SecurityAuthorityPolicy.Evaluate(
            expired, ProtectedOperationKind.ManageUsersOrKeys, NetworkTrustZone.LoopbackCommand, isTlsEncrypted: true, NowUtc);
        Assert.False(expiredDecision.Permitted);
        Assert.Equal("CREDENTIAL_EXPIRED_OR_INVALID", expiredDecision.ReasonCode);

        // Revoked token rejected.
        var revoked = new SecurityPrincipal("admin-1", OperatorRole.Admin, IsAuthenticated: true, ValidExpiryUtc, IsRevoked: true);
        var revokedDecision = SecurityAuthorityPolicy.Evaluate(
            revoked, ProtectedOperationKind.ManageUsersOrKeys, NetworkTrustZone.LoopbackCommand, isTlsEncrypted: true, NowUtc);
        Assert.False(revokedDecision.Permitted);
        Assert.Equal("CREDENTIAL_REVOKED", revokedDecision.ReasonCode);

        // Anonymous command on loopback rejected.
        var anon = new SecurityPrincipal(string.Empty, OperatorRole.Observer, IsAuthenticated: false, null);
        var anonCmd = SecurityAuthorityPolicy.Evaluate(
            anon, ProtectedOperationKind.ArmVehicle, NetworkTrustZone.LoopbackReadOnly, isTlsEncrypted: false, NowUtc);
        Assert.False(anonCmd.Permitted);
        Assert.Equal("AUTHENTICATION_REQUIRED", anonCmd.ReasonCode);

        // Admin authorization NEVER removes local autonomy safety veto on motion/arm/clear operations.
        var adminArm = SecurityAuthorityPolicy.Evaluate(
            admin, ProtectedOperationKind.ArmVehicle, NetworkTrustZone.PrivateLan, isTlsEncrypted: true, NowUtc);
        Assert.True(adminArm.Permitted);
        Assert.True(adminArm.LocalAutonomyVetoStillApplies);
    }

    [Fact]
    public void EndpointMatrix_CoversGatewayRuntimeAndHydroLinkSurfaces()
    {
        Assert.NotEmpty(SecurityAuthorityPolicy.EndpointMatrix);
        Assert.Contains(SecurityAuthorityPolicy.EndpointMatrix, e => e.Surface == "Gateway");
        Assert.Contains(SecurityAuthorityPolicy.EndpointMatrix, e => e.Surface == "Runtime");
        Assert.Contains(SecurityAuthorityPolicy.EndpointMatrix, e => e.Surface == "HydroLink");
        Assert.NotNull(SecurityAuthorityPolicy.FindEndpoint("POST /api/v1/safety/clear-estop"));
        Assert.Equal(OperatorRole.SafetyOfficer, SecurityAuthorityPolicy.FindEndpoint("POST /api/v1/safety/clear-estop")!.MinimumRole);
        Assert.All(SecurityAuthorityPolicy.EndpointMatrix, e => Assert.True(e.RequiresTlsOutsideLoopback));
    }
}
