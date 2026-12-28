/**
 * Shared Web Ops ↔ C# Hydronom.Contracts v1 telemetry, provenance, command, alarm,
 * and Active Digital Twin types (HYD-F10-03 / HYD-O02 / HYD-O03 / HYD-O05 / HYD-ADT-07).
 */

export type DataSourceDomainV1 =
  | "Unknown"
  | "Physical"
  | "SimulationTruth"
  | "SimulationEstimated"
  | "Replay";

export type ClockDomainV1 = "Unknown" | "RealUtc" | "Simulation" | "Replay";

export type OpsRoleV1 = "Observer" | "Operator" | "SafetyOfficer" | "Admin";

export type CommandLifecycleStateV1 =
  | "Pending"
  | "GatewayAccepted"
  | "LocalHydRustVetoed"
  | "Executed"
  | "RejectedUnauthorized"
  | "AmbiguousLostResponse";

export interface DomainProvenanceV1 {
  schemaVersion: 1;
  schemaId: "hydronom.domain_provenance.v1";
  sourceDomain: DataSourceDomainV1;
  clockDomain: ClockDomainV1;
  isSimulated: boolean;
  isReplay: boolean;
  sourceSystem?: string | null;
  truthTraceId?: string | null;
  replayRunId?: string | null;
}

export interface RuntimeStatusV1 {
  schemaVersion: 1;
  observedUtc: string;
  runtimeConnected: boolean;
  lastIngressUtc: string | null;
  lastVehicleTelemetryUtc: string | null;
  observedVehicleId: string | null;
  receivedMessages: number;
  runtimeSensorHealthy: boolean | null;
  lastRuntimeSensorObservationUtc: string | null;
  isSimulated?: boolean;
  isReplay?: boolean;
  fusionInputDomain?: string;
}

export interface GatewayCommandStatusV1 {
  commandId: string;
  vehicleId: string;
  sessionId: string;
  state: CommandLifecycleStateV1;
  revision: number;
  updatedUtc: string;
  reason: string;
}

export interface OpsAlarmRecordV1 {
  alarmId: string;
  vehicleId: string;
  severity: "Info" | "Warning" | "Critical";
  firstSeenUtc: string;
  lastSeenUtc: string;
  acknowledgedBy: string | null;
  acknowledgedUtc: string | null;
  resolved: boolean;
  resolvedUtc: string | null;
  sourceDomain: DataSourceDomainV1;
  message: string;
}

export interface NormalizedGatewayObservation {
  connected: boolean;
  stale: boolean;
  offline: boolean;
  vehicleId: string | null;
  receivedMessages: number;
  sensorHealthy: boolean | null;
  observedUtc: string | null;
  provenanceBadge: "PHYSICAL" | "SIM" | "REPLAY" | "OFFLINE";
  fusionInputDomain: string;
  warnings: string[];
}
