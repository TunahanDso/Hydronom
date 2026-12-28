import type { NormalizedGatewayObservation } from "../model/telemetry.types.ts";
import { validateRuntimeStatusV1 } from "../model/telemetry.schemas.ts";

export const DEFAULT_STALE_THRESHOLD_MS = 5_000;

/**
 * Production guard (HYD-F10-03): mock telemetry streaming is STRICTLY disabled in production builds.
 */
export function isMockTelemetryAllowed(isProductionBuild: boolean): boolean {
  return !isProductionBuild;
}

/**
 * Normalizes a raw C# Gateway RuntimeStatusV1 JSON payload into a safe Web Ops UI observation.
 * Preserves SIM vs REPLAY vs PHYSICAL provenance badges and surfaces disconnect/stale warnings explicitly.
 */
export function normalizeGatewayPayload(
  raw: unknown,
  nowUtcMs: number = Date.now(),
  staleThresholdMs: number = DEFAULT_STALE_THRESHOLD_MS
): NormalizedGatewayObservation {
  const validated = validateRuntimeStatusV1(raw);
  if (!validated.ok || validated.value === null) {
    return {
      connected: false,
      stale: true,
      offline: true,
      vehicleId: null,
      receivedMessages: 0,
      sensorHealthy: null,
      observedUtc: null,
      provenanceBadge: "OFFLINE",
      fusionInputDomain: "Unknown",
      warnings: [
        "Invalid or unavailable Gateway payload.",
        ...validated.errors,
      ],
    };
  }

  const s = validated.value;
  const observedMs = Date.parse(s.observedUtc);
  const telemetryMs = s.lastVehicleTelemetryUtc
    ? Date.parse(s.lastVehicleTelemetryUtc)
    : Number.NaN;
  const ageMs = Number.isFinite(telemetryMs)
    ? nowUtcMs - telemetryMs
    : nowUtcMs - observedMs;
  const stale = !Number.isFinite(ageMs) || ageMs > staleThresholdMs;

  const warnings: string[] = [];
  if (!s.runtimeConnected) {
    warnings.push("Runtime link disconnected from Gateway.");
  }
  if (stale) {
    warnings.push("Telemetry observation is stale (>5s); control actions blocked.");
  }

  let provenanceBadge: NormalizedGatewayObservation["provenanceBadge"] = "PHYSICAL";
  if (s.isReplay === true) {
    provenanceBadge = "REPLAY";
  } else if (s.isSimulated === true) {
    provenanceBadge = "SIM";
  }

  return {
    connected: s.runtimeConnected,
    stale,
    offline: false,
    vehicleId: s.observedVehicleId,
    receivedMessages: s.receivedMessages,
    sensorHealthy: s.runtimeSensorHealthy,
    observedUtc: s.observedUtc,
    provenanceBadge,
    fusionInputDomain: s.fusionInputDomain ?? (s.isSimulated ? "SimulationEstimated" : "Physical"),
    warnings,
  };
}
