import { useCallback, useEffect, useMemo, useState } from "react";
import { useGatewaySettingsStore } from "../../features/gateway/store/gateway-settings.store";
import { useGatewayConnectionStore } from "../../features/gateway/store/gateway-connection.store";

interface DiscoveredDeviceDto {
  stableIdentityKey: string;
  boardId: string;
  revision: string;
  mode: string;
  matchStatus: string;
  pathsDisplay: string;
  automaticWritePermitted: boolean;
}

interface ComponentEvidenceDto {
  componentId: string;
  kind: string;
  bus: string;
  address: string;
  provenance: string | number;
  health: string | number;
  motorEvidence: string | number;
  unknownReason?: string | null;
}

interface ExperimentPlanDto {
  sessionId: string;
  experimentId: string;
  objective: string;
  expectedInformationGain: number;
  maxDurationSeconds: number;
  maxEnergyWh: number;
}

interface ParameterConfidenceDto {
  parameterName: string;
  valueDisplay: string;
  unit: string;
  identifiable: boolean;
  provenance: string;
  envelopeNote: string;
}

interface ModelDecisionDto {
  baseModelHashSha256: string;
  candidateModelHashSha256: string;
  authority: string;
  decision: string;
  decidedAtUtc: string;
}

interface CommissioningStatusDto {
  schemaVersion: number;
  vehicleId: string;
  role: string;
  linkConnected: boolean;
  sessionRevision: number;
  sessionStatus: string;
  activeModelHash: string;
  shadowModelHash?: string | null;
  previousModelHash?: string | null;
  activeExperimentId?: string | null;
  devices: DiscoveredDeviceDto[];
  inventory: ComponentEvidenceDto[];
  profileBuilderPrompts: string[];
  plannedExperiments: ExperimentPlanDto[];
  parameterConfidences: ParameterConfidenceDto[];
  modelHistory: ModelDecisionDto[];
  updatedAtUtc: string;
}

function deriveGatewayHttpOrigin(wsUrl: string): string {
  try {
    const parsed = new URL(wsUrl);
    const protocol = parsed.protocol === "wss:" ? "https:" : "http:";
    return `${protocol}//${parsed.host}`;
  } catch {
    return "http://localhost:5186";
  }
}

export function CommissioningPage() {
  const wsUrl = useGatewaySettingsStore((s) => s.url);
  const gatewayConnected = useGatewayConnectionStore((s) => s.isConnected);
  const gatewayStatus = useGatewayConnectionStore((s) => s.status);

  const httpBase = useMemo(() => deriveGatewayHttpOrigin(wsUrl), [wsUrl]);
  const [bearerToken, setBearerToken] = useState("");
  const [snapshot, setSnapshot] = useState<CommissioningStatusDto | null>(null);
  const [loading, setLoading] = useState(false);
  const [errorMessage, setErrorMessage] = useState<string | null>(null);
  const [actionMessage, setActionMessage] = useState<string | null>(null);

  const buildHeaders = useCallback(
    (includeJson: boolean) => {
      const headers: Record<string, string> = {};
      if (includeJson) headers["Content-Type"] = "application/json";
      const trimmed = bearerToken.trim();
      if (trimmed.length > 0) headers["Authorization"] = `Bearer ${trimmed}`;
      return headers;
    },
    [bearerToken]
  );

  const fetchStatus = useCallback(async () => {
    setLoading(true);
    setErrorMessage(null);
    try {
      const response = await fetch(`${httpBase}/api/v1/commissioning/status`, {
        method: "GET",
        headers: buildHeaders(false)
      });
      if (!response.ok) {
        const errText = await response.text();
        setErrorMessage(`Gateway HTTP ${response.status}: ${errText}`);
        return;
      }
      const data = (await response.json()) as CommissioningStatusDto;
      setSnapshot(data);
    } catch (err) {
      setErrorMessage(
        err instanceof Error
          ? `Gateway commissioning endpoint ulaşılamıyor (${httpBase}): ${err.message}`
          : "Gateway commissioning endpoint ulaşılamıyor."
      );
    } finally {
      setLoading(false);
    }
  }, [httpBase, buildHeaders]);

  useEffect(() => {
    void fetchStatus();
  }, [fetchStatus]);

  // Subscribe to live WebSocket commissioning.state broadcasts from the Gateway
  useEffect(() => {
    let socket: WebSocket | null = null;
    try {
      socket = new WebSocket(wsUrl);
      socket.onmessage = (evt) => {
        try {
          const parsed = JSON.parse(String(evt.data)) as {
            type?: string;
            payload?: CommissioningStatusDto;
          };
          if (parsed.type === "commissioning.state" && parsed.payload) {
            setSnapshot(parsed.payload);
          }
        } catch {
          // Ignore non-JSON or unrelated frames
        }
      };
    } catch {
      // Handled by HTTP status banner
    }
    return () => {
      socket?.close();
    };
  }, [wsUrl]);

  const postAction = useCallback(
    async (path: string, body: Record<string, unknown>) => {
      setActionMessage(null);
      setErrorMessage(null);
      try {
        const response = await fetch(`${httpBase}${path}`, {
          method: "POST",
          headers: buildHeaders(true),
          body: JSON.stringify(body)
        });
        const text = await response.text();
        if (!response.ok) {
          setErrorMessage(`Reddedildi (HTTP ${response.status}): ${text}`);
          return;
        }
        const parsed = JSON.parse(text) as {
          reason?: string;
          snapshot?: CommissioningStatusDto;
        };
        if (parsed.snapshot) setSnapshot(parsed.snapshot);
        setActionMessage(`Gateway onaylandı (actuationAuthorityGranted=false): ${parsed.reason ?? "OK"}`);
      } catch (err) {
        setErrorMessage(
          err instanceof Error ? `İstek hatası: ${err.message}` : "Bilinmeyen ağ hatası"
        );
      }
    },
    [httpBase, buildHeaders]
  );

  return (
    <div className="space-y-6">
      <section className="rounded-3xl border border-slate-800 bg-slate-900 p-6">
        <div className="flex flex-wrap items-start justify-between gap-4">
          <div>
            <div className="text-xs font-semibold uppercase tracking-[0.24em] text-sky-400">
              HYD-AC-19 · Autonomous Commissioning (Web Ops)
            </div>
            <h1 className="mt-2 text-2xl font-bold text-slate-100">
              Device Discovery, System Identification &amp; Digital Twin Models
            </h1>
            <p className="mt-1 text-sm text-slate-400">
              Canlı Gateway API ({httpBase}/api/v1/commissioning/status) · WS ({gatewayStatus})
            </p>
          </div>
          <div className="flex flex-wrap items-center gap-3">
            <input
              type="password"
              value={bearerToken}
              onChange={(e) => setBearerToken(e.target.value)}
              placeholder="Operator Bearer Token (opsiyonel)"
              className="rounded-xl border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-slate-100 placeholder:text-slate-500"
            />
            <button
              type="button"
              onClick={() => void fetchStatus()}
              disabled={loading}
              className="rounded-xl border border-sky-500/40 bg-sky-500/10 px-4 py-2 text-sm font-medium text-sky-300 hover:bg-sky-500/20 disabled:opacity-50"
            >
              {loading ? "Yenileniyor..." : "Gateway'den Yenile"}
            </button>
          </div>
        </div>

        <div className="mt-4 grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
          <MetricCard
            label="Gateway / Runtime Link"
            value={
              snapshot
                ? snapshot.linkConnected
                  ? "CONNECTED"
                  : "DISCONNECTED (Read-Only)"
                : gatewayConnected
                  ? "WS OPEN"
                  : "OFFLINE"
            }
          />
          <MetricCard
            label="Active Role &amp; Revision"
            value={snapshot ? `${snapshot.role} · rev ${snapshot.sessionRevision}` : "—"}
          />
          <MetricCard
            label="Active / Shadow Model"
            value={
              snapshot
                ? `${snapshot.activeModelHash} / ${snapshot.shadowModelHash ?? "none"}`
                : "—"
            }
          />
          <MetricCard
            label="Active Experiment"
            value={snapshot?.activeExperimentId ?? "none"}
          />
        </div>

        {snapshot && (
          <div className="mt-4 rounded-2xl border border-slate-800 bg-slate-950/70 px-4 py-3 text-sm text-slate-300">
            {snapshot.sessionStatus}
          </div>
        )}

        {errorMessage && (
          <div className="mt-4 rounded-2xl border border-rose-500/40 bg-rose-500/10 px-4 py-3 text-sm text-rose-200">
            {errorMessage}
          </div>
        )}

        {actionMessage && (
          <div className="mt-4 rounded-2xl border border-emerald-500/40 bg-emerald-500/10 px-4 py-3 text-sm text-emerald-200">
            {actionMessage}
          </div>
        )}

        <div className="mt-4 flex flex-wrap gap-3">
          <button
            type="button"
            disabled={!snapshot?.shadowModelHash}
            onClick={() =>
              snapshot?.shadowModelHash &&
              void postAction("/api/v1/commissioning/promote", {
                expectedRevision: snapshot.sessionRevision,
                candidateModelHash: snapshot.shadowModelHash
              })
            }
            className="rounded-xl border border-emerald-500/40 bg-emerald-500/10 px-4 py-2 text-sm font-medium text-emerald-200 hover:bg-emerald-500/20 disabled:opacity-40"
          >
            Promote Shadow Model
          </button>
          <button
            type="button"
            disabled={!snapshot?.previousModelHash}
            onClick={() =>
              snapshot &&
              void postAction("/api/v1/commissioning/rollback", {
                expectedRevision: snapshot.sessionRevision,
                reason: "WEB_OPS_OPERATOR_ROLLBACK"
              })
            }
            className="rounded-xl border border-amber-500/40 bg-amber-500/10 px-4 py-2 text-sm font-medium text-amber-200 hover:bg-amber-500/20 disabled:opacity-40"
          >
            Atomic Rollback
          </button>
          <button
            type="button"
            onClick={() =>
              void postAction("/api/v1/commissioning/cancel", {
                reason: "WEB_OPS_OPERATOR_CANCEL"
              })
            }
            className="rounded-xl border border-rose-500/40 bg-rose-500/10 px-4 py-2 text-sm font-medium text-rose-200 hover:bg-rose-500/20"
          >
            Cancel Active Experiment
          </button>
        </div>
      </section>

      <div className="grid gap-6 lg:grid-cols-2">
        <Panel title="Device Manager &amp; Firmware Compatibility">
          {!snapshot || snapshot.devices.length === 0 ? (
            <EmptyState text="Henüz keşfedilmiş cihaz yok (pasif tarama bekleniyor)." />
          ) : (
            <ul className="space-y-2 text-sm">
              {snapshot.devices.map((d) => (
                <li
                  key={d.stableIdentityKey}
                  className="rounded-xl border border-slate-800 bg-slate-950/60 p-3"
                >
                  <div className="font-mono text-xs text-sky-300">{d.stableIdentityKey}</div>
                  <div className="mt-1 text-slate-300">
                    {d.boardId}@{d.revision} · {d.mode} · {d.matchStatus}
                  </div>
                  <div className="text-xs text-slate-500">
                    Paths: {d.pathsDisplay} · AutoWrite: {String(d.automaticWritePermitted)}
                  </div>
                </li>
              ))}
            </ul>
          )}
        </Panel>

        <Panel title="Hardware Inventory (Provenance &amp; Motor Evidence)">
          {!snapshot || snapshot.inventory.length === 0 ? (
            <EmptyState text="Henüz donanım envanteri alınmadı." />
          ) : (
            <ul className="space-y-2 text-sm">
              {snapshot.inventory.map((c) => (
                <li
                  key={c.componentId}
                  className="rounded-xl border border-slate-800 bg-slate-950/60 p-3"
                >
                  <div className="font-semibold text-slate-200">
                    {c.componentId} ({c.kind})
                  </div>
                  <div className="text-xs text-slate-400">
                    Bus: {c.bus}@{c.address} · Provenance: {String(c.provenance)} · Motor:{" "}
                    {String(c.motorEvidence)}
                  </div>
                  {c.unknownReason && (
                    <div className="mt-1 text-xs text-amber-300">{c.unknownReason}</div>
                  )}
                </li>
              ))}
            </ul>
          )}
        </Panel>

        <Panel title="Vehicle Profile Builder (Minimal Required Prompts)">
          {!snapshot || snapshot.profileBuilderPrompts.length === 0 ? (
            <EmptyState text="Eksik kullanıcı girişi bulunmuyor." />
          ) : (
            <ul className="list-disc space-y-1 pl-5 text-sm text-amber-200">
              {snapshot.profileBuilderPrompts.map((p, idx) => (
                <li key={idx}>{p}</li>
              ))}
            </ul>
          )}
        </Panel>

        <Panel title="Experiment Planner &amp; Parameter Confidence">
          {!snapshot ||
          (snapshot.plannedExperiments.length === 0 &&
            snapshot.parameterConfidences.length === 0) ? (
            <EmptyState text="Henüz planlanmış deney veya parametre kestirimi yok." />
          ) : (
            <div className="space-y-3 text-sm">
              {snapshot.plannedExperiments.map((exp) => (
                <div
                  key={exp.experimentId}
                  className="rounded-xl border border-slate-800 bg-slate-950/60 p-3"
                >
                  <div className="font-semibold text-sky-300">{exp.experimentId}</div>
                  <div className="text-xs text-slate-400">
                    {exp.objective} · gain={exp.expectedInformationGain.toFixed(3)} · budget=
                    {exp.maxDurationSeconds}s / {exp.maxEnergyWh}Wh
                  </div>
                </div>
              ))}
              {snapshot.parameterConfidences.map((pc) => (
                <div
                  key={pc.parameterName}
                  className="rounded-xl border border-slate-800 bg-slate-950/60 p-3"
                >
                  <div className="font-semibold text-slate-200">
                    {pc.parameterName}: {pc.valueDisplay} {pc.unit}
                  </div>
                  <div className="text-xs text-slate-400">
                    Identifiable={String(pc.identifiable)} · Provenance={pc.provenance} ·{" "}
                    {pc.envelopeNote}
                  </div>
                </div>
              ))}
            </div>
          )}
        </Panel>
      </div>

      <Panel title="Digital Twin Model Decision History">
        {!snapshot || snapshot.modelHistory.length === 0 ? (
          <EmptyState text="Henüz model terfi veya geri alma kaydı yok." />
        ) : (
          <ul className="space-y-2 text-sm">
            {snapshot.modelHistory.map((m, idx) => (
              <li
                key={`${m.candidateModelHashSha256}-${idx}`}
                className="rounded-xl border border-slate-800 bg-slate-950/60 p-3"
              >
                <div className="font-semibold text-slate-200">
                  {m.decision} ({m.authority})
                </div>
                <div className="font-mono text-xs text-slate-400">
                  {m.baseModelHashSha256} → {m.candidateModelHashSha256} · {m.decidedAtUtc}
                </div>
              </li>
            ))}
          </ul>
        )}
      </Panel>
    </div>
  );
}

function MetricCard({ label, value }: { label: string; value: string }) {
  return (
    <div className="rounded-2xl border border-slate-800 bg-slate-950/70 p-4">
      <div className="text-xs uppercase tracking-wider text-slate-500">{label}</div>
      <div className="mt-1 truncate text-sm font-semibold text-slate-100">{value}</div>
    </div>
  );
}

function Panel({ title, children }: { title: string; children: React.ReactNode }) {
  return (
    <section className="rounded-3xl border border-slate-800 bg-slate-900 p-6">
      <h2 className="mb-4 text-base font-semibold text-slate-100">{title}</h2>
      {children}
    </section>
  );
}

function EmptyState({ text }: { text: string }) {
  return <p className="text-sm text-slate-500">{text}</p>;
}
