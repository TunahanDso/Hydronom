# P07 migration notes

These notes describe how to run the P07 integrity path. They do not include secret values.

## CommandServer

1. Leave `Control:CommandServer:RequireAuthentication=true` and `AllowUnsafeLegacyDevProtocol=false`.
2. Provide a CommandServer HMAC key of at least 16 characters through the environment variable named by `Control:CommandServer:HmacKeyEnvVar` (default `HYDRONOM_COMMAND_SERVER_HMAC_KEY`).
3. Sign every CommandServer JSON command with the authenticated envelope (`type` plus `auth` metadata). Unsigned commands are rejected.
4. `ClearEmergencyStop` requires SafetyOfficer or Admin.
5. Optional: `Control:CommandServer:MaxConcurrentClients` (default 16).

Process tests generate an ephemeral key per Runtime process. Do not copy those test keys into production configuration.

## Gateway → Runtime bridge

The bridge stays fail-closed until it is explicitly enabled.

1. Set Runtime `Control:SignedBridge:Enabled=true` and provide `HYDRONOM_COMMAND_BRIDGE_HMAC_KEY` (or the configured env var).
2. Set Gateway `RuntimeCommandBridge:Enabled=true`, matching host/port/session, and the same bridge key env var.
3. Provide Gateway signing key `HYDRONOM_GATEWAY_SIGNING_KEY`.
4. Keep telemetry on 5055, CommandServer on 5060, signed bridge on 5061 unless a fleet overlay assigns distinct ports.

When the bridge is disabled or unreachable, Gateway returns a non-accepted ACK (`RuntimeUnavailable`). It does not report success for an undelivered command.

## Audit

Persistent NDJSON audit is on by default (`logs/gateway-audit.ndjson`). Production startup rejects a configuration that turns persistence off.

## Resilience Lab

Live Runtime supervision now signs CommandServer commands. Isolated `--sil-session` runs are unchanged. On Linux, the generated link-proxy shim must be executable; the lab now sets that mode.

## HydRust timing

No timeout increase is required for the measured SIL window. Keep `Execution:HydRustHost:ReadTimeoutMs` at the product value (Runtime default 1500 ms unless a scenario overrides it).

## Shared files

This package did not change `Hydronom.sln`, `.github/workflows`, or package dependency versions.
