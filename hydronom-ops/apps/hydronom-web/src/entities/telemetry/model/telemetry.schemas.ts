import type {
  GatewayCommandStatusV1,
  RuntimeStatusV1,
} from "./telemetry.types.ts";

export interface SchemaValidationResult<T> {
  ok: boolean;
  value: T | null;
  errors: string[];
}

function isIsoUtcTimestamp(value: unknown): value is string {
  if (typeof value !== "string" || value.trim().length === 0) {
    return false;
  }
  const parsed = Date.parse(value);
  return Number.isFinite(parsed);
}

/**
 * Validates a C# Gateway RuntimeStatusV1 payload strictly (HYD-F10-03).
 * Rejects unknown versions, invalid timestamps, negative message counts, and inconsistent fields.
 */
export function validateRuntimeStatusV1(
  raw: unknown
): SchemaValidationResult<RuntimeStatusV1> {
  const errors: string[] = [];
  if (typeof raw !== "object" || raw === null) {
    return { ok: false, value: null, errors: ["Payload must be a JSON object."] };
  }

  const obj = raw as Record<string, unknown>;

  if (obj.schemaVersion !== 1) {
    errors.push(`Unsupported schemaVersion '${String(obj.schemaVersion)}'; expected 1.`);
  }
  if (!isIsoUtcTimestamp(obj.observedUtc)) {
    errors.push("observedUtc must be a valid ISO-8601 UTC timestamp.");
  }
  if (typeof obj.runtimeConnected !== "boolean") {
    errors.push("runtimeConnected must be boolean.");
  }
  if (
    typeof obj.receivedMessages !== "number" ||
    !Number.isFinite(obj.receivedMessages) ||
    obj.receivedMessages < 0
  ) {
    errors.push("receivedMessages must be a non-negative finite number.");
  }
  if (obj.lastIngressUtc !== null && !isIsoUtcTimestamp(obj.lastIngressUtc)) {
    errors.push("lastIngressUtc must be null or a valid ISO timestamp.");
  }
  if (
    obj.lastVehicleTelemetryUtc !== null &&
    !isIsoUtcTimestamp(obj.lastVehicleTelemetryUtc)
  ) {
    errors.push("lastVehicleTelemetryUtc must be null or a valid ISO timestamp.");
  }
  if (
    obj.observedVehicleId !== null &&
    obj.lastVehicleTelemetryUtc === null
  ) {
    errors.push(
      "observedVehicleId cannot be set when lastVehicleTelemetryUtc is null."
    );
  }
  if (
    (obj.runtimeSensorHealthy === null) !==
    (obj.lastRuntimeSensorObservationUtc === null)
  ) {
    errors.push(
      "runtimeSensorHealthy and lastRuntimeSensorObservationUtc must both be present or both be null."
    );
  }

  if (errors.length > 0) {
    return { ok: false, value: null, errors };
  }

  return { ok: true, value: obj as unknown as RuntimeStatusV1, errors: [] };
}

/**
 * Validates shared Gateway command lifecycle event payload (HYD-O02).
 */
export function validateGatewayCommandStatusV1(
  raw: unknown
): SchemaValidationResult<GatewayCommandStatusV1> {
  const errors: string[] = [];
  if (typeof raw !== "object" || raw === null) {
    return { ok: false, value: null, errors: ["Command status must be an object."] };
  }

  const obj = raw as Record<string, unknown>;
  const validStates = new Set([
    "Pending",
    "GatewayAccepted",
    "LocalHydRustVetoed",
    "Executed",
    "RejectedUnauthorized",
    "AmbiguousLostResponse",
  ]);

  if (typeof obj.commandId !== "string" || obj.commandId.trim().length === 0) {
    errors.push("commandId is required.");
  }
  if (typeof obj.vehicleId !== "string" || obj.vehicleId.trim().length === 0) {
    errors.push("vehicleId is required.");
  }
  if (typeof obj.sessionId !== "string" || obj.sessionId.trim().length === 0) {
    errors.push("sessionId is required.");
  }
  if (typeof obj.state !== "string" || !validStates.has(obj.state)) {
    errors.push(`Unsupported command state '${String(obj.state)}'.`);
  }
  if (typeof obj.revision !== "number" || obj.revision < 0) {
    errors.push("revision must be >= 0.");
  }
  if (!isIsoUtcTimestamp(obj.updatedUtc)) {
    errors.push("updatedUtc must be valid ISO timestamp.");
  }

  if (errors.length > 0) {
    return { ok: false, value: null, errors };
  }

  return { ok: true, value: obj as unknown as GatewayCommandStatusV1, errors: [] };
}
