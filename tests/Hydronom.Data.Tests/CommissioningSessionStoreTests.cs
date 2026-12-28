using System;
using System.IO;
using Hydronom.Contracts;
using Hydronom.Data.Commissioning;
using Xunit;

namespace Hydronom.Data.Tests;

/// <summary>
/// HYD-AC-01 — Persistent commissioning session, crash/restart recovery, idempotency,
/// and strict identity-change authority revocation.
/// </summary>
public sealed class CommissioningSessionStoreTests
{
    [Fact]
    public void HydAc01_RestartIsIdempotent_RejectsConflictingCorrelation_AndRevokesAuthorityOnIdentityChange()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"hyd_ac01_{Guid.NewGuid():N}");
        var t0 = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
        const string digestA = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        const string digestB = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        const string fw1 = "1111111111111111111111111111111111111111111111111111111111111111";

        try
        {
            var store = CommissioningSessionStore.OpenOrCreate(
                tempDir, "sess-01", "mavera-usv-2026", "ref-stm32h7-dev@revA", digestA, fw1, t0);
            Assert.Equal(CommissioningPhase.Discovery, store.CurrentState.CurrentPhase);
            Assert.False(store.CurrentState.AuthorizationActive);

            // Transition 1: Discovery -> Binding
            var r1 = store.TryTransition(
                "corr-1", "bind-board", CommissioningPhase.Binding, "BOARD_IDENTIFIED",
                "mavera-usv-2026", "ref-stm32h7-dev@revA", digestA, fw1,
                t0.AddSeconds(1), 1.0, 0.0, "UTC+MONOTONIC");
            Assert.Equal(TransitionOutcomeStatus.Applied, r1.Status);
            Assert.Equal(CommissioningPhase.Binding, r1.State.CurrentPhase);

            // Duplicate same correlationId + identical payload -> IdempotentReplay (no duplicate transition!)
            var dup = store.TryTransition(
                "corr-1", "bind-board", CommissioningPhase.Binding, "BOARD_IDENTIFIED",
                "mavera-usv-2026", "ref-stm32h7-dev@revA", digestA, fw1,
                t0.AddSeconds(2), 2.0, 0.0, "UTC+MONOTONIC");
            Assert.Equal(TransitionOutcomeStatus.IdempotentReplay, dup.Status);
            Assert.Single(dup.State.Transitions);

            // Same correlationId + DIFFERENT payload -> RejectedConflictingCorrelationId!
            var conflict = store.TryTransition(
                "corr-1", "tampered-payload", CommissioningPhase.VerifiedLink, "TAMPER",
                "mavera-usv-2026", "ref-stm32h7-dev@revA", digestA, fw1,
                t0.AddSeconds(3), 3.0, 0.0, "UTC+MONOTONIC");
            Assert.Equal(TransitionOutcomeStatus.RejectedConflictingCorrelationId, conflict.Status);

            // Grant authorization -> AuthorizedExperiment
            var auth = store.TryTransition(
                "corr-2", "grant-sil-exp", CommissioningPhase.AuthorizedExperiment, "OPERATOR_AUTHORIZED_SIL",
                "mavera-usv-2026", "ref-stm32h7-dev@revA", digestA, fw1,
                t0.AddSeconds(4), 4.0, 1.0, "SIM", grantAuthorization: true);
            Assert.Equal(TransitionOutcomeStatus.Applied, auth.Status);
            Assert.True(auth.State.AuthorizationActive);

            // Simulate crash/process restart: reopen from disk -> reloads persisted phase, SUSPENDS authorization!
            var reopened = CommissioningSessionStore.OpenOrCreate(
                tempDir, "sess-01", "mavera-usv-2026", "ref-stm32h7-dev@revA", digestA, fw1, t0.AddSeconds(10));
            Assert.Equal(CommissioningPhase.AuthorizedExperiment, reopened.CurrentState.CurrentPhase);
            Assert.False(reopened.CurrentState.AuthorizationActive); // NEVER auto-resumes prior actuation!
            Assert.Equal(2, reopened.CurrentState.Transitions.Count);

            // Attempt to continue with a SECOND vehicle -> REJECTED + authorization remains revoked!
            var secondVehicle = reopened.TryTransition(
                "corr-3", "hijack-second-vehicle", CommissioningPhase.Evaluation, "TRY_SECOND_VEHICLE",
                "derun-uuv-2026", "ref-stm32h7-dev@revA", digestB, fw1,
                t0.AddSeconds(11), 11.0, 2.0, "SIM", grantAuthorization: true);
            Assert.Equal(TransitionOutcomeStatus.RejectedIdentityMismatch, secondVehicle.Status);
            Assert.False(secondVehicle.State.AuthorizationActive);
            Assert.True(File.Exists(Path.Combine(tempDir, "transitions.jsonl")));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
