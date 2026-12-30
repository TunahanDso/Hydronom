using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Contracts;

namespace HydronomOps.Gateway.Services.State;

public interface IGatewayHardwareTelemetryStore
{
    bool TryUpdate(HardwareSensorSuiteSnapshotV1 snapshot, out string? error);
    HardwareSensorSuiteSnapshotV1? GetVehicleSnapshot(string vehicleId);
    IReadOnlyList<HardwareSensorSuiteSnapshotV1> GetAllSnapshots();
}

/// <summary>
/// P10.2 Section 10: Thread-safe store holding validated read-only hardware sensor &amp; communication link
/// telemetry snapshots per vehicle for Gateway HTTP API and Studio Ops clients.
/// Rejects invalid contracts or spoofed physical provenance fail-closed.
/// </summary>
public sealed class GatewayHardwareTelemetryStore : IGatewayHardwareTelemetryStore
{
    private readonly ConcurrentDictionary<string, HardwareSensorSuiteSnapshotV1> _snapshots =
        new(StringComparer.OrdinalIgnoreCase);

    public bool TryUpdate(HardwareSensorSuiteSnapshotV1 snapshot, out string? error)
    {
        if (snapshot is null || !snapshot.IsValid())
        {
            error = "INVALID_HARDWARE_TELEMETRY_CONTRACT";
            return false;
        }

        _snapshots[snapshot.VehicleId.Trim()] = snapshot;
        error = null;
        return true;
    }

    public HardwareSensorSuiteSnapshotV1? GetVehicleSnapshot(string vehicleId)
    {
        if (string.IsNullOrWhiteSpace(vehicleId))
            return null;
        return _snapshots.TryGetValue(vehicleId.Trim(), out var snap) ? snap : null;
    }

    public IReadOnlyList<HardwareSensorSuiteSnapshotV1> GetAllSnapshots() =>
        _snapshots.Values.OrderBy(s => s.VehicleId, StringComparer.OrdinalIgnoreCase).ToArray();
}
