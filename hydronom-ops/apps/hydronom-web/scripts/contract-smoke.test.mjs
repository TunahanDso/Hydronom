import test from "node:test";
import assert from "node:assert/strict";
import { validateRuntimeStatusV1, validateGatewayCommandStatusV1 } from "../src/entities/telemetry/model/telemetry.schemas.ts";
import { normalizeGatewayPayload, isMockTelemetryAllowed } from "../src/entities/telemetry/lib/normalize-gateway-payload.ts";
import { BrowserCommandSessionGuard } from "../src/entities/telemetry/model/gateway-events.ts";

test("HYD-F10-03: validates C# Gateway golden RuntimeStatusV1 and preserves SIM/REPLAY provenance", () => {
  const goldenSim = {
    schemaVersion: 1,
    observedUtc: "2026-06-01T12:00:10.000Z",
    runtimeConnected: true,
    lastIngressUtc: "2026-06-01T12:00:09.500Z",
    lastVehicleTelemetryUtc: "2026-06-01T12:00:09.500Z",
    observedVehicleId: "mavera-usv-2026",
    receivedMessages: 128,
    runtimeSensorHealthy: true,
    lastRuntimeSensorObservationUtc: "2026-06-01T12:00:09.500Z",
    isSimulated: true,
    isReplay: false,
    fusionInputDomain: "SimulationEstimated",
  };

  const valid = validateRuntimeStatusV1(goldenSim);
  assert.equal(valid.ok, true);

  const normalized = normalizeGatewayPayload(
    goldenSim,
    Date.parse("2026-06-01T12:00:10.500Z")
  );
  assert.equal(normalized.connected, true);
  assert.equal(normalized.stale, false);
  assert.equal(normalized.provenanceBadge, "SIM");
  assert.equal(normalized.vehicleId, "mavera-usv-2026");

  // Production build MUST disable mock telemetry streams.
  assert.equal(isMockTelemetryAllowed(true), false);
  assert.equal(isMockTelemetryAllowed(false), true);

  // Negative: invalid schemaVersion rejected cleanly without fabricating data.
  const bad = normalizeGatewayPayload({ ...goldenSim, schemaVersion: 99 });
  assert.equal(bad.offline, true);
  assert.equal(bad.provenanceBadge, "OFFLINE");
});

test("HYD-O02 & HYD-O03: validates shared command states, blocks stale post-sleep commands, and enforces revocation", () => {
  const vetoStatus = validateGatewayCommandStatusV1({
    commandId: "cmd-01",
    vehicleId: "mavera-usv-2026",
    sessionId: "sess-a",
    state: "LocalHydRustVetoed",
    revision: 4,
    updatedUtc: "2026-06-01T12:00:12.000Z",
    reason: "Local safety veto active",
  });
  assert.equal(vetoStatus.ok, true);

  const guard = new BrowserCommandSessionGuard("sess-mobile-1", 5_000);
  const t0 = 1_000_000;

  // Fresh command allowed once.
  assert.equal(guard.evaluateCommandDispatch("cmd-1", t0, t0 + 500).allowed, true);
  // Duplicate replay blocked.
  assert.equal(guard.evaluateCommandDispatch("cmd-1", t0, t0 + 600).allowed, false);
  // Mobile browser sleep > 5s blocks stale command on wake.
  assert.equal(guard.evaluateCommandDispatch("cmd-2", t0, t0 + 15_000).allowed, false);

  // Offline mode blocks commands.
  guard.markOffline(true);
  assert.equal(guard.evaluateCommandDispatch("cmd-3", t0 + 20_000, t0 + 20_100).allowed, false);
  guard.markOffline(false);

  // Remote session revocation permanently blocks commands.
  guard.revokeSession();
  assert.equal(guard.evaluateCommandDispatch("cmd-4", t0 + 21_000, t0 + 21_100).allowed, false);
});
