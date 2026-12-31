using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Hydronom.Contracts;
using HydronomOps.Gateway.Infrastructure.Time;

namespace HydronomOps.Gateway.Services.State;

public interface IGatewayHardwareTelemetryStore
{
    bool TryUpdate(HardwareSensorSuiteSnapshotV1 snapshot, out string? error);
    HardwareSensorSuiteSnapshotV1? GetVehicleSnapshot(string vehicleId);
    IReadOnlyList<HardwareSensorSuiteSnapshotV1> GetAllSnapshots();
    long AcceptedCount { get; }
    long RejectedCount { get; }
}

/// <summary>
/// P10.2 / P13-02: Thread-safe, temporally hardened store holding validated read-only hardware sensor &amp;
/// communication link telemetry snapshots per vehicle for Gateway HTTP API and Studio Ops clients.
///
/// Enforces ALL P13-02 invariants:
/// - Rejects invalid/malformed vehicle IDs
/// - Rejects missing/unknown provenance or invalid contracts
/// - Rejects cross-vehicle sensor contamination (DeviceId prefixed for a different vehicle)
/// - Rejects future timestamps beyond allowed wall-clock skew
/// - Rejects older/stale timestamps and older simulation times (newer data is NEVER overwritten by older data)
/// - Rejects exact duplicate snapshots
/// - Rejects late-arriving records from superseded prior sessions
/// - Preserves strict separation between Simulation clock (SimTimeSeconds) and RealWallClockUtc
/// - Atomic concurrency safety across simultaneous writers
/// </summary>
public sealed class GatewayHardwareTelemetryStore : IGatewayHardwareTelemetryStore
{
    private static readonly Regex ValidVehicleIdRegex = new(@"^[A-Za-z0-9][A-Za-z0-9._\-]{1,63}$", RegexOptions.Compiled);

    private readonly object _gate = new();
    private readonly ISystemClock _clock;
    private readonly TimeSpan _maxFutureSkew;
    private readonly Dictionary<string, VehicleSlot> _slots = new(StringComparer.OrdinalIgnoreCase);

    private long _acceptedCount;
    private long _rejectedCount;

    private sealed class VehicleSlot
    {
        public required HardwareSensorSuiteSnapshotV1 Latest { get; set; }
        public required DateTimeOffset LatestWallClockUtc { get; set; }
        public string? ActiveSessionId { get; set; }
        public HashSet<string> RetiredSessionIds { get; } = new(StringComparer.Ordinal);
    }

    public GatewayHardwareTelemetryStore(
        ISystemClock? clock = null,
        TimeSpan? maxFutureSkew = null)
    {
        _clock = clock ?? new SystemClock();
        _maxFutureSkew = maxFutureSkew ?? TimeSpan.FromSeconds(5);
    }

    public long AcceptedCount { get { lock (_gate) return _acceptedCount; } }
    public long RejectedCount { get { lock (_gate) return _rejectedCount; } }

    public bool TryUpdate(HardwareSensorSuiteSnapshotV1 snapshot, out string? error)
    {
        lock (_gate)
        {
            if (snapshot is null || !snapshot.IsValid())
            {
                _rejectedCount++;
                error = "INVALID_HARDWARE_TELEMETRY_CONTRACT";
                return false;
            }

            string vehicleId = snapshot.VehicleId.Trim();
            if (!ValidVehicleIdRegex.IsMatch(vehicleId))
            {
                _rejectedCount++;
                error = "INVALID_VEHICLE_ID";
                return false;
            }

            // Explicit source / provenance verification + cross-vehicle contamination guard
            foreach (var s in snapshot.Sensors)
            {
                if (s.ProvenanceMode == HardwareTelemetryProvenanceV1.Unknown)
                {
                    _rejectedCount++;
                    error = "MISSING_SENSOR_PROVENANCE";
                    return false;
                }

                // If DeviceId carries an explicit vehicle prefix ("vehId:sensorName"), it MUST match snapshot.VehicleId
                // (exact match or family prefix matching "<prefix>-<instance>", never another vehicle or instance)
                int colonIdx = s.DeviceId.IndexOf(':');
                if (colonIdx > 0)
                {
                    string prefix = s.DeviceId[..colonIdx].Trim();
                    bool matchesVehicle =
                        string.Equals(prefix, vehicleId, StringComparison.OrdinalIgnoreCase) ||
                        vehicleId.StartsWith(prefix + "-", StringComparison.OrdinalIgnoreCase);
                    if (!string.IsNullOrEmpty(prefix) && !matchesVehicle)
                    {
                        _rejectedCount++;
                        error = $"CROSS_VEHICLE_DATA_CONTAMINATION:sensor_prefix={prefix},vehicle={vehicleId}";
                        return false;
                    }
                }
            }

            // Separate real wall-clock freshness check from simulation time!
            var nowWallUtc = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
            var incomingWallUtc = snapshot.RealWallClockUtc ?? snapshot.GeneratedUtc;
            bool isSimulationOrReplay = snapshot.Sensors.Count > 0 &&
                                        snapshot.Sensors.All(s => s.ProvenanceMode != HardwareTelemetryProvenanceV1.Physical);

            // Real wall-clock future skew check (always enforced on RealWallClockUtc, and on GeneratedUtc when no SimTimeSeconds separates them)
            if (snapshot.RealWallClockUtc.HasValue)
            {
                if (snapshot.RealWallClockUtc.Value > nowWallUtc + _maxFutureSkew)
                {
                    _rejectedCount++;
                    error = $"FUTURE_WALL_CLOCK_TIMESTAMP:{snapshot.RealWallClockUtc.Value:O}";
                    return false;
                }
            }
            else if (!snapshot.SimTimeSeconds.HasValue && snapshot.GeneratedUtc > nowWallUtc + _maxFutureSkew)
            {
                _rejectedCount++;
                error = $"FUTURE_TIMESTAMP:{snapshot.GeneratedUtc:O}";
                return false;
            }
            else if (isSimulationOrReplay && snapshot.GeneratedUtc > nowWallUtc + TimeSpan.FromDays(3650))
            {
                _rejectedCount++;
                error = $"IMPLAUSIBLE_FUTURE_TIMESTAMP:{snapshot.GeneratedUtc:O}";
                return false;
            }

            string? incomingSession = string.IsNullOrWhiteSpace(snapshot.SessionId) ? null : snapshot.SessionId.Trim();

            if (_slots.TryGetValue(vehicleId, out var slot))
            {
                // 1. Reject packets belonging to an already-retired previous session!
                if (incomingSession is not null && slot.RetiredSessionIds.Contains(incomingSession))
                {
                    _rejectedCount++;
                    error = $"RETIRED_SESSION_RECORD_REJECTED:{incomingSession}";
                    return false;
                }

                bool sameSession = string.Equals(incomingSession, slot.ActiveSessionId, StringComparison.Ordinal);

                if (sameSession)
                {
                    // Older timestamp rejected — newer data can NEVER be overwritten by older data
                    if (snapshot.GeneratedUtc < slot.Latest.GeneratedUtc)
                    {
                        _rejectedCount++;
                        error = $"STALE_OLDER_TIMESTAMP:{snapshot.GeneratedUtc:O}<{slot.Latest.GeneratedUtc:O}";
                        return false;
                    }

                    // Older simulation time rejected within same session
                    if (snapshot.SimTimeSeconds.HasValue && slot.Latest.SimTimeSeconds.HasValue &&
                        snapshot.SimTimeSeconds.Value < slot.Latest.SimTimeSeconds.Value)
                    {
                        _rejectedCount++;
                        error = $"STALE_SIM_TIME:{snapshot.SimTimeSeconds.Value:F3}<{slot.Latest.SimTimeSeconds.Value:F3}";
                        return false;
                    }

                    // Older sequence rejected within same session
                    if (snapshot.Sequence.HasValue && slot.Latest.Sequence.HasValue &&
                        snapshot.Sequence.Value < slot.Latest.Sequence.Value)
                    {
                        _rejectedCount++;
                        error = $"STALE_SEQUENCE:{snapshot.Sequence.Value}<{slot.Latest.Sequence.Value}";
                        return false;
                    }

                    // Duplicate record rejected (same timestamp and same sequence/simTime)
                    bool sameSeq = snapshot.Sequence == slot.Latest.Sequence;
                    bool sameSim = snapshot.SimTimeSeconds == slot.Latest.SimTimeSeconds;
                    if (snapshot.GeneratedUtc == slot.Latest.GeneratedUtc && sameSeq && sameSim)
                    {
                        _rejectedCount++;
                        error = "DUPLICATE_TELEMETRY_RECORD";
                        return false;
                    }
                }
                else
                {
                    // Different session ID: accept ONLY if wall clock / GeneratedUtc is strictly newer than current active session!
                    if (incomingWallUtc <= slot.LatestWallClockUtc)
                    {
                        _rejectedCount++;
                        error = $"STALE_PRIOR_SESSION_REJECTED:incoming={incomingSession ?? "<none>"}";
                        return false;
                    }

                    if (slot.ActiveSessionId is not null)
                        slot.RetiredSessionIds.Add(slot.ActiveSessionId);
                    slot.ActiveSessionId = incomingSession;
                }

                slot.Latest = snapshot with { VehicleId = vehicleId };
                slot.LatestWallClockUtc = incomingWallUtc;
            }
            else
            {
                _slots[vehicleId] = new VehicleSlot
                {
                    Latest = snapshot with { VehicleId = vehicleId },
                    LatestWallClockUtc = incomingWallUtc,
                    ActiveSessionId = incomingSession
                };
            }

            _acceptedCount++;
            error = null;
            return true;
        }
    }

    public HardwareSensorSuiteSnapshotV1? GetVehicleSnapshot(string vehicleId)
    {
        if (string.IsNullOrWhiteSpace(vehicleId))
            return null;
        lock (_gate)
            return _slots.TryGetValue(vehicleId.Trim(), out var slot) ? slot.Latest : null;
    }

    public IReadOnlyList<HardwareSensorSuiteSnapshotV1> GetAllSnapshots()
    {
        lock (_gate)
            return _slots.Values.Select(s => s.Latest).OrderBy(s => s.VehicleId, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
