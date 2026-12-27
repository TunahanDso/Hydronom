using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace Hydronom.Contracts;

[Flags]
public enum MotionAxisMask : byte
{
    None = 0,
    Surge = 1 << 0,
    Sway = 1 << 1,
    Heave = 1 << 2,
    Roll = 1 << 3,
    Pitch = 1 << 4,
    Yaw = 1 << 5,
    AllSixDof = Surge | Sway | Heave | Roll | Pitch | Yaw
}

public enum MotionTargetSemantic : byte
{
    NeutralStop = 0,
    BodyVelocity = 1,
    BodyWrench = 2,
    HeadingDepthSpeed = 3
}

public enum MotionTargetLifecycleState : byte
{
    AwaitingAck = 0,
    Accepted = 1,
    Applied = 2,
    Constrained = 3,
    Rejected = 4,
    Expired = 5,
    AckTimeoutUnknown = 6
}

public enum MotionTargetRejectReason : byte
{
    None = 0,
    InvalidPayload = 1,
    UnauthorizedAxis = 2,
    ConflictingCommandId = 3,
    StaleSession = 4,
    LocalSafetyVeto = 5,
    InvalidLease = 6
}

/// <summary>
/// HYD-L04 HR/2 MotionTarget payload (fixed 88-byte little-endian wire layout matching
/// <c>hydrust_core::motion_target::MotionTarget</c>).
/// </summary>
public sealed record HydroLinkMotionTargetV2(
    ulong CommandId,
    ulong ReplacesCommandId,
    ulong SessionId,
    ulong SessionEpoch,
    MotionTargetSemantic Semantic,
    HydroLinkFrameMask ReferenceFrame,
    MotionAxisMask AxesMask,
    uint LeaseMs,
    double Surge,
    double Sway,
    double Heave,
    double Roll,
    double Pitch,
    double Yaw)
{
    public const int WirePayloadLength = 88;
    public const uint MaxLeaseMs = 5_000;

    public bool IsValid()
    {
        if (CommandId == 0 ||
            SessionId == 0 ||
            !Enum.IsDefined(Semantic) ||
            LeaseMs == 0 || LeaseMs > MaxLeaseMs)
        {
            return false;
        }

        // ReferenceFrame must be exactly one known frame bit among Map, Odom, BaseLink
        uint f = (uint)ReferenceFrame;
        if (f == 0 || (f & (f - 1)) != 0 ||
            (ReferenceFrame & ~(HydroLinkFrameMask.Map | HydroLinkFrameMask.Odom | HydroLinkFrameMask.BaseLink)) != 0)
        {
            return false;
        }

        if (((byte)AxesMask & ~(byte)MotionAxisMask.AllSixDof) != 0)
            return false;

        if (!double.IsFinite(Surge) || !double.IsFinite(Sway) || !double.IsFinite(Heave) ||
            !double.IsFinite(Roll) || !double.IsFinite(Pitch) || !double.IsFinite(Yaw))
        {
            return false;
        }

        // Unrequested axes must be strictly zero so hidden setpoints cannot bypass axis authorization.
        if (!AxesMask.HasFlag(MotionAxisMask.Surge) && Surge != 0.0) return false;
        if (!AxesMask.HasFlag(MotionAxisMask.Sway) && Sway != 0.0) return false;
        if (!AxesMask.HasFlag(MotionAxisMask.Heave) && Heave != 0.0) return false;
        if (!AxesMask.HasFlag(MotionAxisMask.Roll) && Roll != 0.0) return false;
        if (!AxesMask.HasFlag(MotionAxisMask.Pitch) && Pitch != 0.0) return false;
        if (!AxesMask.HasFlag(MotionAxisMask.Yaw) && Yaw != 0.0) return false;

        return true;
    }

    public int EncodePayload(Span<byte> destination)
    {
        if (!IsValid())
            throw new ArgumentException("MotionTarget failed validation and cannot be encoded.");
        if (destination.Length < WirePayloadLength)
            throw new ArgumentException($"Destination must be at least {WirePayloadLength} bytes.", nameof(destination));

        BinaryPrimitives.WriteUInt64LittleEndian(destination[0..8], CommandId);
        BinaryPrimitives.WriteUInt64LittleEndian(destination[8..16], ReplacesCommandId);
        BinaryPrimitives.WriteUInt64LittleEndian(destination[16..24], SessionId);
        BinaryPrimitives.WriteUInt64LittleEndian(destination[24..32], SessionEpoch);
        destination[32] = (byte)Semantic;
        destination[33] = (byte)AxesMask;
        BinaryPrimitives.WriteUInt16LittleEndian(destination[34..36], (ushort)ReferenceFrame);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[36..40], LeaseMs);
        BinaryPrimitives.WriteDoubleLittleEndian(destination[40..48], Surge);
        BinaryPrimitives.WriteDoubleLittleEndian(destination[48..56], Sway);
        BinaryPrimitives.WriteDoubleLittleEndian(destination[56..64], Heave);
        BinaryPrimitives.WriteDoubleLittleEndian(destination[64..72], Roll);
        BinaryPrimitives.WriteDoubleLittleEndian(destination[72..80], Pitch);
        BinaryPrimitives.WriteDoubleLittleEndian(destination[80..88], Yaw);
        return WirePayloadLength;
    }

    public static bool TryDecodePayload(ReadOnlySpan<byte> payload, out HydroLinkMotionTargetV2? target)
    {
        target = null;
        if (payload.Length != WirePayloadLength)
            return false;

        var semantic = (MotionTargetSemantic)payload[32];
        var axes = (MotionAxisMask)payload[33];
        var frame = (HydroLinkFrameMask)BinaryPrimitives.ReadUInt16LittleEndian(payload[34..36]);

        var candidate = new HydroLinkMotionTargetV2(
            CommandId: BinaryPrimitives.ReadUInt64LittleEndian(payload[0..8]),
            ReplacesCommandId: BinaryPrimitives.ReadUInt64LittleEndian(payload[8..16]),
            SessionId: BinaryPrimitives.ReadUInt64LittleEndian(payload[16..24]),
            SessionEpoch: BinaryPrimitives.ReadUInt64LittleEndian(payload[24..32]),
            Semantic: semantic,
            ReferenceFrame: frame,
            AxesMask: axes,
            LeaseMs: BinaryPrimitives.ReadUInt32LittleEndian(payload[36..40]),
            Surge: BinaryPrimitives.ReadDoubleLittleEndian(payload[40..48]),
            Sway: BinaryPrimitives.ReadDoubleLittleEndian(payload[48..56]),
            Heave: BinaryPrimitives.ReadDoubleLittleEndian(payload[56..64]),
            Roll: BinaryPrimitives.ReadDoubleLittleEndian(payload[64..72]),
            Pitch: BinaryPrimitives.ReadDoubleLittleEndian(payload[72..80]),
            Yaw: BinaryPrimitives.ReadDoubleLittleEndian(payload[80..88]));

        if (!candidate.IsValid())
            return false;

        target = candidate;
        return true;
    }

    /// <summary>
    /// Canonical FNV-1a 64-bit digest over wire payload matching <c>hydrust_core::motion_target::fnv1a64</c>.
    /// </summary>
    public ulong ComputeContentDigestU64()
    {
        Span<byte> buf = stackalloc byte[WirePayloadLength];
        EncodePayload(buf);
        return Fnv1a64(buf);
    }

    public static ulong Fnv1a64(ReadOnlySpan<byte> bytes)
    {
        ulong hash = 0xcbf29ce484222325UL;
        foreach (byte b in bytes)
        {
            hash ^= b;
            hash *= 0x100000001b3UL;
        }
        return hash;
    }
}

public sealed record HydroLinkMotionTargetAckV2(
    ulong CommandId,
    MotionTargetLifecycleState State,
    MotionTargetRejectReason RejectReason,
    MotionAxisMask AppliedAxesMask,
    bool IsIdempotentDuplicate,
    ulong ExpiresAtMs);

/// <summary>
/// Receiver-side motion-target lifecycle guard enforcing idempotency, conflicting command-ID rejection,
/// axis authorization, local safety veto, and bounded lease expiry.
/// </summary>
public sealed class HydroLinkMotionTargetLifecycleGuard
{
    private readonly record struct LedgerRecord(ulong ContentDigest, HydroLinkMotionTargetAckV2 Ack);

    private readonly ulong _expectedSessionId;
    private readonly ulong _expectedSessionEpoch;
    private readonly MotionAxisMask _authorizedAxesMask;
    private readonly Dictionary<ulong, LedgerRecord> _ledger = new();

    private ulong? _activeCommandId;
    private ulong _activeExpiresAtMs;
    private MotionTargetLifecycleState _activeState = MotionTargetLifecycleState.Expired;

    public HydroLinkMotionTargetLifecycleGuard(
        ulong expectedSessionId,
        ulong expectedSessionEpoch,
        MotionAxisMask authorizedAxesMask)
    {
        _expectedSessionId = expectedSessionId;
        _expectedSessionEpoch = expectedSessionEpoch;
        _authorizedAxesMask = authorizedAxesMask & MotionAxisMask.AllSixDof;
    }

    public MotionTargetLifecycleState ActiveState => _activeState;
    public ulong? ActiveCommandId => _activeCommandId;

    public HydroLinkMotionTargetAckV2? Tick(ulong nowMs)
    {
        if (_activeCommandId.HasValue && nowMs >= _activeExpiresAtMs)
        {
            ulong expiredId = _activeCommandId.Value;
            _activeCommandId = null;
            _activeState = MotionTargetLifecycleState.Expired;
            return new HydroLinkMotionTargetAckV2(
                expiredId,
                MotionTargetLifecycleState.Expired,
                MotionTargetRejectReason.None,
                MotionAxisMask.None,
                IsIdempotentDuplicate: false,
                ExpiresAtMs: _activeExpiresAtMs);
        }

        return null;
    }

    public HydroLinkMotionTargetAckV2 Process(
        HydroLinkMotionTargetV2 target,
        ulong nowMs,
        bool localSafetyAllowsMotion,
        bool constrainedByLimits = false)
    {
        ArgumentNullException.ThrowIfNull(target);
        Tick(nowMs);

        if (!target.IsValid())
        {
            return new HydroLinkMotionTargetAckV2(
                target.CommandId,
                MotionTargetLifecycleState.Rejected,
                MotionTargetRejectReason.InvalidPayload,
                MotionAxisMask.None,
                false,
                0);
        }

        ulong digest = target.ComputeContentDigestU64();

        if (_ledger.TryGetValue(target.CommandId, out var existing))
        {
            if (existing.ContentDigest == digest)
                return existing.Ack with { IsIdempotentDuplicate = true };

            return new HydroLinkMotionTargetAckV2(
                target.CommandId,
                MotionTargetLifecycleState.Rejected,
                MotionTargetRejectReason.ConflictingCommandId,
                MotionAxisMask.None,
                false,
                0);
        }

        if (target.SessionId != _expectedSessionId || target.SessionEpoch != _expectedSessionEpoch)
        {
            return Record(target.CommandId, digest, new HydroLinkMotionTargetAckV2(
                target.CommandId, MotionTargetLifecycleState.Rejected, MotionTargetRejectReason.StaleSession,
                MotionAxisMask.None, false, 0));
        }

        if ((target.AxesMask & ~_authorizedAxesMask) != 0)
        {
            return Record(target.CommandId, digest, new HydroLinkMotionTargetAckV2(
                target.CommandId, MotionTargetLifecycleState.Rejected, MotionTargetRejectReason.UnauthorizedAxis,
                MotionAxisMask.None, false, 0));
        }

        if (!localSafetyAllowsMotion && target.Semantic != MotionTargetSemantic.NeutralStop)
        {
            return Record(target.CommandId, digest, new HydroLinkMotionTargetAckV2(
                target.CommandId, MotionTargetLifecycleState.Rejected, MotionTargetRejectReason.LocalSafetyVeto,
                MotionAxisMask.None, false, 0));
        }

        ulong expiresAt = nowMs + target.LeaseMs;
        var state = constrainedByLimits
            ? MotionTargetLifecycleState.Constrained
            : MotionTargetLifecycleState.Applied;

        _activeCommandId = target.CommandId;
        _activeExpiresAtMs = expiresAt;
        _activeState = state;

        return Record(target.CommandId, digest, new HydroLinkMotionTargetAckV2(
            target.CommandId, state, MotionTargetRejectReason.None,
            target.AxesMask, false, expiresAt));
    }

    private HydroLinkMotionTargetAckV2 Record(ulong commandId, ulong digest, HydroLinkMotionTargetAckV2 ack)
    {
        _ledger[commandId] = new LedgerRecord(digest, ack);
        return ack;
    }
}

/// <summary>
/// Host-side ACK lifecycle tracker proving that ACK loss NEVER fabricates <see cref="MotionTargetLifecycleState.Applied"/>.
/// </summary>
public sealed class HydroLinkMotionTargetHostTracker
{
    private readonly record struct PendingCommand(ulong CommandId, ulong AckDeadlineMs, MotionTargetLifecycleState State);
    private readonly Dictionary<ulong, PendingCommand> _commands = new();

    public MotionTargetLifecycleState RegisterSubmitted(ulong commandId, ulong nowMs, uint ackTimeoutMs)
    {
        if (commandId == 0)
            throw new ArgumentOutOfRangeException(nameof(commandId));
        if (ackTimeoutMs == 0)
            throw new ArgumentOutOfRangeException(nameof(ackTimeoutMs));

        _commands[commandId] = new PendingCommand(commandId, nowMs + ackTimeoutMs, MotionTargetLifecycleState.AwaitingAck);
        return MotionTargetLifecycleState.AwaitingAck;
    }

    public MotionTargetLifecycleState OnAckReceived(HydroLinkMotionTargetAckV2 ack)
    {
        ArgumentNullException.ThrowIfNull(ack);
        if (_commands.TryGetValue(ack.CommandId, out var existing))
        {
            _commands[ack.CommandId] = existing with { State = ack.State };
            return ack.State;
        }
        return ack.State;
    }

    public MotionTargetLifecycleState GetState(ulong commandId, ulong nowMs)
    {
        if (!_commands.TryGetValue(commandId, out var entry))
            return MotionTargetLifecycleState.AckTimeoutUnknown;

        if (entry.State == MotionTargetLifecycleState.AwaitingAck && nowMs >= entry.AckDeadlineMs)
        {
            var timedOut = entry with { State = MotionTargetLifecycleState.AckTimeoutUnknown };
            _commands[commandId] = timedOut;
            return MotionTargetLifecycleState.AckTimeoutUnknown;
        }

        return entry.State;
    }
}
