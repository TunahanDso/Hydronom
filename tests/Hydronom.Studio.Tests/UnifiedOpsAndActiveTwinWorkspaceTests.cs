using Hydronom.Contracts;
using Hydronom.Studio.Client.DigitalTwin;
using Hydronom.Studio.Client.Ops;
using Xunit;

namespace Hydronom.Studio.Tests;

/// <summary>
/// HYD-F10-01..04, HYD-O01..O05, and HYD-ADT-07 unified Studio Ops, Web Ops equivalence,
/// control lease handover, alarm inspection, legacy transition, and Active Twin Studio Workspace tests.
/// </summary>
public sealed class UnifiedOpsAndActiveTwinWorkspaceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 6, 1, 14, 0, 0, TimeSpan.Zero);

    [Fact]
    public void O01_O02_F10_04_ExclusiveLeaseHandover_LocalVeto_AmbiguousLoss_AndDualClientEquivalence()
    {
        var hub = new UnifiedOpsAuthorityHub();
        var studioOp = new StudioOpsClientSession("studio-op-1", OpsRole.Operator);
        var webObserver = new StudioOpsClientSession("web-obs-1", OpsRole.Observer);
        var webOp2 = new StudioOpsClientSession("web-op-2", OpsRole.Operator);

        // 1. Observer cannot acquire lease or send commands.
        Assert.False(hub.RequestControlLease("mavera-usv-2026", webObserver.ClientId, webObserver.Role, T0).Granted);
        var obsCmd = hub.SubmitCommand("cmd-obs", "mavera-usv-2026", "s1", webObserver.ClientId, webObserver.Role, false, T0);
        Assert.Equal(OpsCommandState.RejectedUnauthorized, obsCmd.State);

        // 2. Exclusive lease: Studio Operator acquires lease; second Operator CANNOT hold simultaneously!
        Assert.True(hub.RequestControlLease("mavera-usv-2026", studioOp.ClientId, studioOp.Role, T0).Granted);
        Assert.False(hub.RequestControlLease("mavera-usv-2026", webOp2.ClientId, webOp2.Role, T0.AddSeconds(1)).Granted);

        // 3. Gateway acceptance followed by HydRust local veto surfaces accurately; lost response never claims success!
        var accepted = hub.SubmitCommand("cmd-1", "mavera-usv-2026", "s1", studioOp.ClientId, studioOp.Role, false, T0.AddSeconds(2));
        Assert.Equal(OpsCommandState.GatewayAccepted, accepted.State);
        var vetoed = hub.RecordLocalHydRustVeto("cmd-1", "HydRust local geofence veto", T0.AddSeconds(3));
        Assert.Equal(OpsCommandState.LocalHydRustVetoed, vetoed.State);

        var cmd2 = hub.SubmitCommand("cmd-2", "mavera-usv-2026", "s1", studioOp.ClientId, studioOp.Role, false, T0.AddSeconds(4));
        var ambig = hub.RecordLostResponseAmbiguous(cmd2.CommandId, T0.AddSeconds(9));
        Assert.Equal(OpsCommandState.AmbiguousLostResponse, ambig.State);

        // 4. Explicit handover transfers lease to webOp2 -> old holder's next command is REJECTED!
        var handover = hub.HandoverControlLease("mavera-usv-2026", studioOp.ClientId, webOp2.ClientId, webOp2.Role, T0.AddSeconds(10));
        Assert.True(handover.Transferred);
        var oldHolderCmd = hub.SubmitCommand("cmd-old", "mavera-usv-2026", "s1", studioOp.ClientId, studioOp.Role, false, T0.AddSeconds(11));
        Assert.Equal(OpsCommandState.RejectedLeaseLost, oldHolderCmd.State);

        // 5. Studio Ops & Web Ops synchronize to identical revision & provenance after reconnect!
        studioOp.SyncFromHub(hub, DataSourceDomainV1.SimulationEstimated, connected: true, stale: false);
        webObserver.SyncFromHub(hub, DataSourceDomainV1.SimulationEstimated, connected: true, stale: false);
        Assert.Equal(studioOp.LastSyncedRevision, webObserver.LastSyncedRevision);
        Assert.Equal("SIM", studioOp.ProvenanceBadge);
        Assert.Equal("SIM", webObserver.ProvenanceBadge);
        Assert.True(studioOp.CanSendControlCommands);
        Assert.False(webObserver.CanSendControlCommands); // Observer disabled

        // Disconnect marks stale & disables commands immediately.
        studioOp.SyncFromHub(hub, DataSourceDomainV1.SimulationEstimated, connected: false, stale: true);
        Assert.False(studioOp.CanSendControlCommands);
        Assert.True(studioOp.ComputeNextReconnectBackoff() > TimeSpan.Zero);
    }

    [Fact]
    public void O05_O04_AlarmStore_AckNeverResolves_CriticalPinnedUnderFlood_AndLegacyTransitionsComplete()
    {
        var store = new OpsAlarmInspectionStore(maxNonCriticalCount: 25);
        store.RaiseOrUpdate("ALM-CRIT-1", "mavera-usv-2026", OpsAlarmSeverity.Critical, DataSourceDomainV1.SimulationEstimated, T0, 42.5, "Thruster starboard overcurrent");

        // Flood 200 low-severity Info events -> Critical fault MUST NOT be lost!
        for (int i = 0; i < 200; i++)
        {
            store.RaiseOrUpdate($"INFO-{i}", "mavera-usv-2026", OpsAlarmSeverity.Info, DataSourceDomainV1.SimulationEstimated, T0.AddSeconds(i), 42.5 + i, "Routine heartbeat");
        }

        Assert.Single(store.ActiveCriticalAlarms);
        Assert.Equal(DataSourceDomainV1.SimulationEstimated, store.ActiveCriticalAlarms[0].SourceDomain);

        // Reading / acknowledging alarm MUST NOT resolve the fault!
        Assert.True(store.AcknowledgeAlarm("ALM-CRIT-1", "op-tunahan", T0.AddMinutes(1)));
        Assert.Single(store.ActiveCriticalAlarms);
        Assert.False(store.ActiveCriticalAlarms[0].IsResolved);
        Assert.Equal("op-tunahan", store.ActiveCriticalAlarms[0].AcknowledgedBy);

        // True resolution clears active list.
        Assert.True(store.ResolveAlarm("ALM-CRIT-1", T0.AddMinutes(2)));
        Assert.Empty(store.ActiveCriticalAlarms);

        // HYD-O04 legacy app transition coverage.
        Assert.Contains(LegacyApplicationTransitionRegistry.Entries, e => e.LegacyApp == "Hydronom.GroundStation");
        Assert.Contains(LegacyApplicationTransitionRegistry.Entries, e => e.LegacyApp == "Hydronom.ControlApp");
    }

    [Fact]
    public void Adt07_ActiveTwinStudioWorkspace_SeparatesSources_NeverLabelsSimAsPhysical_FreezesOnStale_EnforcesRbac()
    {
        var ws = new ActiveTwinStudioWorkspaceViewModel();
        Assert.False(ws.HasDirectActuatorWriteAccess);
        Assert.True(ws.RuntimeIndependentOfUiGpu);

        // 1. Fresh SIM overlay -> labeled SIM (never PHYSICAL), motion live, Observer rejected, Operator allowed!
        var simOverlay = new ActiveTwinOverlayChannel(
            EventId: "evt-1001",
            VehicleId: "mavera-usv-2026",
            ProfileId: "hydronom_usv_mavera_2026",
            ProfileHashSha256: "prof-sha",
            ModelHashSha256: "model-sha",
            SourceDomain: DataSourceDomainV1.SimulationEstimated,
            TimestampUtc: T0,
            FreshnessAgeSeconds: 0.2,
            IsStaleOrDisconnected: false,
            ObservedPosX: 10.0, ObservedPosY: 2.0,
            TwinPredictedPosX: 10.1, TwinPredictedPosY: 2.0,
            ForecastEnvelopeRadiusM: 0.4,
            ResidualZScore: 0.8,
            FaultClassification: "NominalModel",
            Confidence: 0.95);

        ws.ApplyTwinOverlay(simOverlay);
        Assert.Equal("SIM", ws.DomainLabel);
        Assert.False(ws.IsMotionFrozenForStaleData);
        Assert.Equal("evt-1001", ws.ActiveEventId);
        Assert.False(ws.EvaluateGovernanceAction(OpsRole.Observer, "request_param_promotion").Allowed);
        Assert.True(ws.EvaluateGovernanceAction(OpsRole.Operator, "request_param_promotion").Allowed);

        // 2. Replay overlay NEVER receives PHYSICAL label!
        ws.ApplyTwinOverlay(simOverlay with { SourceDomain = DataSourceDomainV1.Replay });
        Assert.Equal("REPLAY", ws.DomainLabel);

        // 3. Stale/disconnected stream freezes motion (zero fake movement) and blocks governance actions!
        ws.ApplyTwinOverlay(simOverlay with { FreshnessAgeSeconds = 12.0, IsStaleOrDisconnected = true });
        Assert.True(ws.IsMotionFrozenForStaleData);
        Assert.False(ws.EvaluateGovernanceAction(OpsRole.Operator, "request_param_promotion").Allowed);
    }
}
