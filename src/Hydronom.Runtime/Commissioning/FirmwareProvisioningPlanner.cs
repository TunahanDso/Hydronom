using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace Hydronom.Runtime.Commissioning;

public enum FirmwarePlanAction
{
    NoOpAlreadyCurrent,
    ReadyToInstall,
    RejectedIncompatibleTarget,
    RejectedInvalidSignature,
    RejectedUnauthorizedDowngrade,
    RejectedNoRecoveryPathForUnattended,
    RejectedHydroLinkIncompatible
}

public sealed record FirmwarePackageDescriptor(
    string PackageId,
    string BoardId,
    string BoardRevision,
    Version FirmwareVersion,
    int HydroLinkMajorVersion,
    byte[] PayloadBytes,
    string ExpectedSha256Hex,
    string SignatureHex);

public sealed record InstalledTargetFirmwareState(
    string BoardId,
    string BoardRevision,
    Version? CurrentVersion,
    string? CurrentDigestSha256,
    int SupportedHydroLinkMajor,
    bool HasVerifiedRecoveryPath,
    bool ConfigBackupCaptured);

public sealed record FirmwareProvisioningPlan(
    FirmwarePlanAction Action,
    string PackageId,
    string TargetBoardId,
    string TargetRevision,
    string PackageDigestSha256,
    bool RequiresBackupBeforeWrite,
    bool CanExecuteWrite,
    string Reason);

public sealed record VirtualBootloaderExecutionResult(
    bool Succeeded,
    bool RolledBackToBackup,
    bool ReconnectedVerified,
    string ActiveFirmwareDigestSha256,
    string Reason,
    IReadOnlyList<string> RecoveryTrace);

/// <summary>
/// HYD-AC-04: Firmware compatibility, signature verification, and recovery planner.
/// Strictly separates plan creation from virtual bootloader execution (ZERO physical flashing here!).
/// </summary>
public sealed class FirmwareProvisioningPlanner
{
    private readonly byte[] _trustedSigningKey;

    public FirmwareProvisioningPlanner(byte[] trustedSigningKey)
    {
        if (trustedSigningKey is null || trustedSigningKey.Length < 16)
            throw new ArgumentException("Trusted signing key must be >= 16 bytes.", nameof(trustedSigningKey));
        _trustedSigningKey = (byte[])trustedSigningKey.Clone();
    }

    public string SignPayload(byte[] payload)
    {
        using var hmac = new HMACSHA256(_trustedSigningKey);
        return Convert.ToHexString(hmac.ComputeHash(payload)).ToLowerInvariant();
    }

    public static string ComputeDigest(byte[] payload) =>
        Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();

    public FirmwareProvisioningPlan CreatePlan(
        InstalledTargetFirmwareState target,
        FirmwarePackageDescriptor package,
        bool allowAuthorizedDowngrade = false,
        bool unattendedExecution = false)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(package);

        string actualDigest = ComputeDigest(package.PayloadBytes);
        string expectedSig = SignPayload(package.PayloadBytes);

        if (!string.Equals(actualDigest, package.ExpectedSha256Hex, StringComparison.OrdinalIgnoreCase) ||
            !CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(expectedSig),
                Encoding.ASCII.GetBytes((package.SignatureHex ?? string.Empty).ToLowerInvariant())))
        {
            return new FirmwareProvisioningPlan(
                FirmwarePlanAction.RejectedInvalidSignature, package.PackageId, target.BoardId, target.BoardRevision,
                actualDigest, true, false, "PACKAGE_DIGEST_OR_SIGNATURE_MISMATCH");
        }

        if (!string.Equals(target.BoardId, package.BoardId, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(target.BoardRevision, package.BoardRevision, StringComparison.OrdinalIgnoreCase))
        {
            return new FirmwareProvisioningPlan(
                FirmwarePlanAction.RejectedIncompatibleTarget, package.PackageId, target.BoardId, target.BoardRevision,
                actualDigest, true, false, $"TARGET_MISMATCH:{target.BoardId}@{target.BoardRevision}!=package({package.BoardId}@{package.BoardRevision})");
        }

        if (package.HydroLinkMajorVersion != target.SupportedHydroLinkMajor)
        {
            return new FirmwareProvisioningPlan(
                FirmwarePlanAction.RejectedHydroLinkIncompatible, package.PackageId, target.BoardId, target.BoardRevision,
                actualDigest, true, false, $"HYDROLINK_MAJOR_MISMATCH:target={target.SupportedHydroLinkMajor},pkg={package.HydroLinkMajorVersion}");
        }

        if (target.CurrentVersion is not null &&
            target.CurrentVersion == package.FirmwareVersion &&
            string.Equals(target.CurrentDigestSha256, actualDigest, StringComparison.OrdinalIgnoreCase))
        {
            return new FirmwareProvisioningPlan(
                FirmwarePlanAction.NoOpAlreadyCurrent, package.PackageId, target.BoardId, target.BoardRevision,
                actualDigest, false, false, "FIRMWARE_ALREADY_CURRENT_NOOP");
        }

        if (target.CurrentVersion is not null && package.FirmwareVersion < target.CurrentVersion && !allowAuthorizedDowngrade)
        {
            return new FirmwareProvisioningPlan(
                FirmwarePlanAction.RejectedUnauthorizedDowngrade, package.PackageId, target.BoardId, target.BoardRevision,
                actualDigest, true, false, $"UNAUTHORIZED_DOWNGRADE:{target.CurrentVersion}->{package.FirmwareVersion}");
        }

        if (unattendedExecution && !target.HasVerifiedRecoveryPath)
        {
            return new FirmwareProvisioningPlan(
                FirmwarePlanAction.RejectedNoRecoveryPathForUnattended, package.PackageId, target.BoardId, target.BoardRevision,
                actualDigest, true, false, "UNATTENDED_FLASH_WITHOUT_RECOVERY_PATH_FORBIDDEN");
        }

        return new FirmwareProvisioningPlan(
            FirmwarePlanAction.ReadyToInstall, package.PackageId, target.BoardId, target.BoardRevision,
            actualDigest, RequiresBackupBeforeWrite: !target.ConfigBackupCaptured, CanExecuteWrite: true,
            Reason: "PLAN_VERIFIED_FOR_VIRTUAL_OR_AUTHORIZED_BOOTLOADER");
    }
}

/// <summary>
/// Software-only virtual bootloader simulator for HYD-AC-04 interruption, corruption, rollback, and reconnect testing.
/// NEVER performs physical hardware flashing!
/// </summary>
public sealed class VirtualBootloaderExecutor
{
    public string ActiveDigestSha256 { get; private set; }
    public string BackupDigestSha256 { get; private set; }

    public VirtualBootloaderExecutor(string initialFirmwareDigestSha256)
    {
        ActiveDigestSha256 = initialFirmwareDigestSha256;
        BackupDigestSha256 = initialFirmwareDigestSha256;
    }

    public VirtualBootloaderExecutionResult ExecutePlan(
        FirmwareProvisioningPlan plan,
        byte[] payloadBytes,
        bool injectMidWriteInterruption = false,
        bool injectCorruptWireBytes = false)
    {
        var trace = new List<string>();
        if (!plan.CanExecuteWrite || plan.Action != FirmwarePlanAction.ReadyToInstall)
        {
            trace.Add($"REJECTED_PLAN:{plan.Action}");
            return new VirtualBootloaderExecutionResult(false, false, true, ActiveDigestSha256, plan.Reason, trace);
        }

        BackupDigestSha256 = ActiveDigestSha256;
        trace.Add($"BACKUP_PINNED:{BackupDigestSha256}");

        byte[] staged = (byte[])payloadBytes.Clone();
        if (injectCorruptWireBytes && staged.Length > 0)
            staged[0] ^= 0xFF;

        if (injectMidWriteInterruption)
        {
            trace.Add("MID_WRITE_POWER_OR_LINK_INTERRUPTION");
            ActiveDigestSha256 = BackupDigestSha256;
            trace.Add($"ROLLBACK_RESTORED:{ActiveDigestSha256}");
            trace.Add("RECONNECT_HEALTH_VERIFIED");
            return new VirtualBootloaderExecutionResult(
                Succeeded: false, RolledBackToBackup: true, ReconnectedVerified: true,
                ActiveFirmwareDigestSha256: ActiveDigestSha256, Reason: "INTERRUPTED_ROLLED_BACK_CLEANLY", RecoveryTrace: trace);
        }

        string stagedDigest = FirmwareProvisioningPlanner.ComputeDigest(staged);
        if (!string.Equals(stagedDigest, plan.PackageDigestSha256, StringComparison.OrdinalIgnoreCase))
        {
            trace.Add($"CRC_DIGEST_VERIFICATION_FAILED:{stagedDigest}");
            ActiveDigestSha256 = BackupDigestSha256;
            trace.Add($"ROLLBACK_RESTORED:{ActiveDigestSha256}");
            trace.Add("RECONNECT_HEALTH_VERIFIED");
            return new VirtualBootloaderExecutionResult(
                Succeeded: false, RolledBackToBackup: true, ReconnectedVerified: true,
                ActiveFirmwareDigestSha256: ActiveDigestSha256, Reason: "CORRUPT_STAGED_IMAGE_ROLLED_BACK", RecoveryTrace: trace);
        }

        ActiveDigestSha256 = stagedDigest;
        trace.Add($"IMAGE_ACTIVATED:{ActiveDigestSha256}");
        trace.Add("RECONNECT_HANDSHAKE_VERIFIED");
        return new VirtualBootloaderExecutionResult(
            Succeeded: true, RolledBackToBackup: false, ReconnectedVerified: true,
            ActiveFirmwareDigestSha256: ActiveDigestSha256, Reason: "VIRTUAL_INSTALL_VERIFIED", RecoveryTrace: trace);
    }
}
