using System;
using Hydronom.Contracts;
using Xunit;

namespace Hydronom.Core.Tests.Contracts;

/// <summary>
/// HYD-L04 motion target &amp; ACK lifecycle tests: idempotency, conflicting command-ID rejection,
/// unauthorized axis rejection, constrained vs applied vs expired transitions, and no fabricated
/// Applied state on ACK loss.
/// </summary>
public sealed class HydroLinkMotionTargetTests
{
    private static HydroLinkMotionTargetV2 CreateTarget(
        ulong commandId,
        MotionAxisMask axes = MotionAxisMask.Surge | MotionAxisMask.Yaw,
        double surge = 1.2,
        double yaw = 0.25,
        double heave = 0.0,
        uint leaseMs = 500,
        ulong replacesId = 0) =>
        new(
            CommandId: commandId,
            ReplacesCommandId: replacesId,
            SessionId: 1001,
            SessionEpoch: 5,
            Semantic: MotionTargetSemantic.BodyVelocity,
            ReferenceFrame: HydroLinkFrameMask.BaseLink,
            AxesMask: axes,
            LeaseMs: leaseMs,
            Surge: surge,
            Sway: 0.0,
            Heave: heave,
            Roll: 0.0,
            Pitch: 0.0,
            Yaw: yaw);

    [Fact]
    public void WireRoundTrip_AndLifecycleTransitions_DistinguishAppliedConstrainedRejectedAndExpired()
    {
        var target = CreateTarget(commandId: 10, leaseMs: 400);
        Span<byte> buf = stackalloc byte[HydroLinkMotionTargetV2.WirePayloadLength];
        Assert.Equal(88, target.EncodePayload(buf));
        Assert.True(HydroLinkMotionTargetV2.TryDecodePayload(buf, out var decoded));
        Assert.Equal(target, decoded);

        var guard = new HydroLinkMotionTargetLifecycleGuard(
            expectedSessionId: 1001,
            expectedSessionEpoch: 5,
            authorizedAxesMask: MotionAxisMask.Surge | MotionAxisMask.Yaw);

        // 1. First execution -> Applied
        var ack1 = guard.Process(target, nowMs: 1000, localSafetyAllowsMotion: true, constrainedByLimits: false);
        Assert.Equal(MotionTargetLifecycleState.Applied, ack1.State);
        Assert.False(ack1.IsIdempotentDuplicate);
        Assert.Equal(1400UL, ack1.ExpiresAtMs);

        // 2. Same CommandId + identical content -> idempotent duplicate (NOT re-executed, lease NOT extended!)
        var ackDup = guard.Process(target, nowMs: 1200, localSafetyAllowsMotion: true, constrainedByLimits: false);
        Assert.True(ackDup.IsIdempotentDuplicate);
        Assert.Equal(MotionTargetLifecycleState.Applied, ackDup.State);
        Assert.Equal(1400UL, ackDup.ExpiresAtMs);

        // 3. Same CommandId + DIFFERENT content -> Rejected ConflictingCommandId!
        var conflicting = target with { Surge = 2.5 };
        var ackConflict = guard.Process(conflicting, nowMs: 1250, localSafetyAllowsMotion: true);
        Assert.Equal(MotionTargetLifecycleState.Rejected, ackConflict.State);
        Assert.Equal(MotionTargetRejectReason.ConflictingCommandId, ackConflict.RejectReason);

        // 4. Unauthorized axis (Heave on surface USV authorized only for Surge|Yaw) -> Rejected UnauthorizedAxis!
        var unauthorizedAxis = CreateTarget(commandId: 11, axes: MotionAxisMask.Surge | MotionAxisMask.Heave, surge: 1.0, yaw: 0.0, heave: -0.5);
        var ackAxis = guard.Process(unauthorizedAxis, nowMs: 1260, localSafetyAllowsMotion: true);
        Assert.Equal(MotionTargetLifecycleState.Rejected, ackAxis.State);
        Assert.Equal(MotionTargetRejectReason.UnauthorizedAxis, ackAxis.RejectReason);

        // 5. Replacement target clamped by local HydRust limits -> Constrained (distinct from Applied)
        var constrainedTarget = CreateTarget(commandId: 12, replacesId: 10, leaseMs: 300);
        var ackConstrained = guard.Process(constrainedTarget, nowMs: 1300, localSafetyAllowsMotion: true, constrainedByLimits: true);
        Assert.Equal(MotionTargetLifecycleState.Constrained, ackConstrained.State);
        Assert.Equal(1600UL, ackConstrained.ExpiresAtMs);

        // 6. Lease expiry -> Expired
        var expired = guard.Tick(nowMs: 1600);
        Assert.NotNull(expired);
        Assert.Equal(MotionTargetLifecycleState.Expired, expired!.State);
        Assert.Equal(12UL, expired.CommandId);
        Assert.Equal(MotionTargetLifecycleState.Expired, guard.ActiveState);
    }

    [Fact]
    public void AckLoss_NeverFabricatesAppliedStateOnHostTracker()
    {
        var tracker = new HydroLinkMotionTargetHostTracker();
        Assert.Equal(MotionTargetLifecycleState.AwaitingAck, tracker.RegisterSubmitted(commandId: 77, nowMs: 5000, ackTimeoutMs: 150));

        // Before timeout -> still AwaitingAck (never Applied)
        Assert.Equal(MotionTargetLifecycleState.AwaitingAck, tracker.GetState(77, nowMs: 5100));

        // After ACK timeout without ACK receipt -> AckTimeoutUnknown (NEVER fabricated as Applied!)
        var stateAfterLoss = tracker.GetState(77, nowMs: 5150);
        Assert.Equal(MotionTargetLifecycleState.AckTimeoutUnknown, stateAfterLoss);
        Assert.NotEqual(MotionTargetLifecycleState.Applied, stateAfterLoss);
    }

    [Fact]
    public void HiddenSetpointOnUnrequestedAxis_IsRejectedByValidation()
    {
        // Sway is NOT in AxesMask, yet Sway = 0.5 -> strictly invalid
        var sneakingSway = CreateTarget(commandId: 99) with { Sway = 0.5 };
        Assert.False(sneakingSway.IsValid());
    }
}
