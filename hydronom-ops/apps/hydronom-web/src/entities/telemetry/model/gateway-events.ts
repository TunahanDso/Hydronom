import type {
  GatewayCommandStatusV1,
  OpsAlarmRecordV1,
  RuntimeStatusV1,
} from "./telemetry.types.ts";

export type GatewayStreamEventV1 =
  | { type: "runtime.status.v1"; payload: RuntimeStatusV1 }
  | { type: "command.status.v1"; payload: GatewayCommandStatusV1 }
  | { type: "alarm.event.v1"; payload: OpsAlarmRecordV1 }
  | { type: "session.revoked.v1"; sessionId: string; reason: string }
  | { type: "connection.offline.v1"; reason: string };

export interface BrowserCommandDispatchDecision {
  allowed: boolean;
  reason: string;
}

/**
 * Browser-side safety & resilience session guard (HYD-O03):
 * - Blocks stale command transmission after mobile browser sleep/resume.
 * - Immediately enforces remote session revocation.
 * - Explicitly marks server-unreachable sessions offline (never simulates success).
 */
export class BrowserCommandSessionGuard {
  private readonly sessionId: string;
  private revoked = false;
  private offline = false;
  private readonly seenCommandIds = new Set<string>();
  private readonly maxCommandAgeMs: number;
  private lowBandwidthMode = false;

  constructor(sessionId: string, maxCommandAgeMs = 5_000) {
    this.sessionId = sessionId;
    this.maxCommandAgeMs = maxCommandAgeMs;
  }

  public getSessionId(): string {
    return this.sessionId;
  }

  public isRevoked(): boolean {
    return this.revoked;
  }

  public isOffline(): boolean {
    return this.offline;
  }

  public isLowBandwidthMode(): boolean {
    return this.lowBandwidthMode;
  }

  public setLowBandwidthMode(enabled: boolean): void {
    this.lowBandwidthMode = enabled;
  }

  public markOffline(offline: boolean): void {
    this.offline = offline;
  }

  public revokeSession(): void {
    this.revoked = true;
  }

  public evaluateCommandDispatch(
    commandId: string,
    createdAtEpochMs: number,
    nowEpochMs: number
  ): BrowserCommandDispatchDecision {
    if (this.revoked) {
      return {
        allowed: false,
        reason: "Remote session has been revoked; command transmission blocked.",
      };
    }
    if (this.offline) {
      return {
        allowed: false,
        reason: "Gateway connection is offline; refusing to queue or fake command execution.",
      };
    }
    const ageMs = nowEpochMs - createdAtEpochMs;
    if (!Number.isFinite(ageMs) || ageMs < -1_000 || ageMs > this.maxCommandAgeMs) {
      return {
        allowed: false,
        reason: `Stale command rejected after browser sleep/delay (age=${ageMs}ms > ${this.maxCommandAgeMs}ms).`,
      };
    }
    if (this.seenCommandIds.has(commandId)) {
      return {
        allowed: false,
        reason: `Duplicate commandId '${commandId}' blocked on reconnect/resume.`,
      };
    }
    this.seenCommandIds.add(commandId);
    return { allowed: true, reason: "Command authorized for transmission." };
  }
}
