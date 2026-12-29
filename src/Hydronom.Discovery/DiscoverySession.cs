using System.Text.Json;

namespace Hydronom.Discovery;

public sealed class DiscoverySession
{
    public const int DefaultSeed = 20261229;

    private readonly CalibrationEngine _calibration = new();
    private readonly CalibrationStore _store = new();
    private readonly DiscoveryEngine _discovery = new();
    private readonly Dictionary<string, CalibrationRequest> _requests = new(StringComparer.Ordinal);
    private DiscoverySessionState _state = new();

    public DiscoverySessionState State => _state with
    {
        CalibrationHistory = _store.History.ToArray(),
        CalibrationBundles = _requests.Select(kv => new PersistedCalibrationBundle(kv.Key, kv.Value, kv.Value.Holdout)).ToArray()
    };

    public DiscoverySessionState DiscoverSimulated(string scenario, int seed)
    {
        var fabric = SimulatedCatalog.CreateFabric(scenario);
        var result = _discovery.Discover(fabric, DiscoveryManifest.Default(scenario), SimulatedCatalog.ExpectedDefaultSensors);
        _store.Load(Array.Empty<CalibrationRecord>());
        _requests.Clear();
        _state = new DiscoverySessionState
        {
            Seed = seed,
            Scenario = scenario,
            DiscoveredUtc = DateTimeOffset.UnixEpoch.AddSeconds(seed),
            Inventory = result.Inventory,
            MissingExpectedSensors = result.MissingExpectedSensors,
            CalibrationHistory = Array.Empty<CalibrationRecord>(),
            Notes = new[]
            {
                "Virtual transports only; physical device scanning is disabled.",
                "PWM and analog declarations do not create device identity.",
                "Calibration activation requires explicit operator approval.",
                $"seed={seed}",
                $"scenario={scenario}"
            }
        };
        return State;
    }

    public IReadOnlyList<CalibrationRecord> RunCalibration(int seed, string? inventoryKey = null)
    {
        if (_state.Inventory.Count == 0)
            throw new InvalidOperationException("DISCOVER_FIRST");

        var truth = SyntheticMeasurements.DefaultTruth(seed);
        var targets = _state.Inventory
            .Where(r => r.IdentityStatus is IdentityStatus.Identified or IdentityStatus.TypeIdentified)
            .Where(r => r.DeviceType is not null)
            .Where(r => inventoryKey is null || r.InventoryKey == inventoryKey)
            .ToArray();

        var produced = new List<CalibrationRecord>();
        foreach (var device in targets)
        {
            foreach (var kind in KindsFor(device))
            {
                string binding = device.DeviceIdentity ?? device.InventoryKey;
                var request = SyntheticMeasurements.BuildRequest(kind, binding, device.InventoryKey, truth, includeHoldout: true);
                int version = _store.NextVersion(device.InventoryKey, kind);
                string? previous = _store.LatestRecordId(device.InventoryKey, kind);
                var candidate = _calibration.Estimate(request, version, previous);
                _store.Add(candidate);
                _requests[candidate.RecordId] = request;
                produced.Add(candidate);
            }
        }

        _state = State;
        return produced;
    }

    public IReadOnlyList<CalibrationRecord> EvaluateCandidates(DateTimeOffset? nowUtc = null, bool activateValidated = false)
    {
        var now = nowUtc ?? DateTimeOffset.UnixEpoch.AddYears(56);
        var updated = new List<CalibrationRecord>();
        foreach (var record in _store.History.Where(r => r.State == CalibrationRecordState.Candidate).ToArray())
        {
            if (!_requests.TryGetValue(record.RecordId, out var request))
            {
                var persisted = _state.CalibrationBundles.FirstOrDefault(b => b.RecordId == record.RecordId);
                if (persisted is null)
                {
                    var rejected = record with { State = CalibrationRecordState.Rejected, Reason = "HOLDOUT_REQUIRED" };
                    Replace(record.RecordId, rejected);
                    updated.Add(rejected);
                    continue;
                }
                request = persisted.Training with { Holdout = persisted.Holdout };
                _requests[record.RecordId] = request;
            }
            var holdout = request.Holdout;
            var evaluated = _calibration.Evaluate(record, holdout, MaxHoldout(record.Kind));
            Replace(record.RecordId, evaluated);
            if (activateValidated && evaluated.State == CalibrationRecordState.Validated)
                evaluated = _store.Activate(evaluated.RecordId, now);
            updated.Add(evaluated);
        }

        _store.ExpireStale(now);
        RefreshInventoryCalibrationStatus();
        _state = State;
        return updated;
    }

    public CalibrationRecord Activate(string recordId, DateTimeOffset? nowUtc = null)
    {
        var activated = _store.Activate(recordId, nowUtc ?? DateTimeOffset.UnixEpoch.AddYears(56));
        RefreshInventoryCalibrationStatus();
        _state = State;
        return activated;
    }

    public CalibrationRecord Rollback(string inventoryKey, CalibrationKind kind, DateTimeOffset? nowUtc = null)
    {
        var restored = _store.Rollback(inventoryKey, kind, nowUtc ?? DateTimeOffset.UnixEpoch.AddYears(56));
        RefreshInventoryCalibrationStatus();
        _state = State;
        return restored;
    }

    public void ExpireNow(DateTimeOffset nowUtc)
    {
        _store.ExpireStale(nowUtc);
        RefreshInventoryCalibrationStatus();
        _state = State;
    }

    public void ApplyReplacementScenario(int seed)
    {
        var previous = _state.Inventory
            .Where(r => !string.IsNullOrWhiteSpace(r.MountId))
            .GroupBy(r => r.MountId!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var history = _store.History.ToArray();
        var fabric = SimulatedCatalog.CreateFabric("replaced-device");
        var result = _discovery.Discover(fabric, DiscoveryManifest.Default("replaced-device"), SimulatedCatalog.ExpectedDefaultSensors);
        _store.Load(history);
        _state = new DiscoverySessionState
        {
            Seed = seed,
            Scenario = "replaced-device",
            DiscoveredUtc = DateTimeOffset.UnixEpoch.AddSeconds(seed),
            Inventory = result.Inventory,
            MissingExpectedSensors = result.MissingExpectedSensors,
            CalibrationHistory = history,
            Notes = new[] { "Device replacement re-scan; previous calibration history retained until identity checks expire it." }
        };

        foreach (var old in previous.Values)
        {
            var current = _state.Inventory.FirstOrDefault(r =>
                string.Equals(r.MountId, old.MountId, StringComparison.Ordinal) && r.Transport == old.Transport);
            if (current is null)
                continue;
            if (old.IdentityStatus == IdentityStatus.TypeIdentified || current.IdentityStatus == IdentityStatus.TypeIdentified)
            {
                foreach (var rec in _store.History.Where(r => r.InventoryKey == old.InventoryKey).ToArray())
                {
                    Replace(rec.RecordId, rec with { RequiresOperatorReconfirm = true, Reason = "OPERATOR_RECONFIRM_REQUIRED" });
                }
            }
            else if (!string.Equals(old.DeviceIdentity, current.DeviceIdentity, StringComparison.Ordinal))
            {
                _store.InvalidateForIdentityChange(old.InventoryKey, current.DeviceIdentity);
            }
        }

        RefreshInventoryCalibrationStatus();
        _state = State;
    }

    public void Save(string stateDir)
    {
        Directory.CreateDirectory(stateDir);
        File.WriteAllText(Path.Combine(stateDir, "session.json"), JsonSerializer.Serialize(State, DiscoveryJson.Options));
    }

    public void Load(string stateDir)
    {
        string path = Path.Combine(stateDir, "session.json");
        if (!File.Exists(path))
            throw new InvalidOperationException("SESSION_NOT_FOUND");
        var loaded = JsonSerializer.Deserialize<DiscoverySessionState>(File.ReadAllText(path), DiscoveryJson.Options)
                     ?? throw new InvalidOperationException("SESSION_CORRUPT");
        _state = loaded;
        _store.Load(loaded.CalibrationHistory);
        _requests.Clear();
        foreach (var bundle in loaded.CalibrationBundles)
            _requests[bundle.RecordId] = bundle.Training with { Holdout = bundle.Holdout };
    }

    public string ExportJson() => JsonSerializer.Serialize(State, DiscoveryJson.Options);

    private void Replace(string recordId, CalibrationRecord updated)
    {
        var history = _store.History.ToList();
        int idx = history.FindIndex(r => r.RecordId == recordId);
        if (idx >= 0)
        {
            history[idx] = updated;
            _store.Load(history);
        }
    }

    private void RefreshInventoryCalibrationStatus()
    {
        var inventory = _state.Inventory.Select(item =>
        {
            var active = _store.History.LastOrDefault(r => r.InventoryKey == item.InventoryKey && r.State == CalibrationRecordState.Active);
            var latest = _store.History.LastOrDefault(r => r.InventoryKey == item.InventoryKey);
            string? status = active is not null ? "Active" : latest?.State.ToString();
            return item with { CalibrationStatus = status ?? item.CalibrationStatus };
        }).ToArray();
        _state = _state with { Inventory = inventory, CalibrationHistory = _store.History.ToArray() };
    }

    private static IEnumerable<CalibrationKind> KindsFor(HardwareInventoryRecord device)
    {
        if (string.Equals(device.DeviceType, "Imu", StringComparison.OrdinalIgnoreCase))
        {
            yield return CalibrationKind.ImuBias;
            yield return CalibrationKind.AccelerometerOffset;
            yield return CalibrationKind.CoordinateAlignment;
            yield return CalibrationKind.NoiseEstimation;
            yield return CalibrationKind.DriftEstimation;
            yield return CalibrationKind.SensorTimeOffset;
        }
        else if (string.Equals(device.DeviceType, "Magnetometer", StringComparison.OrdinalIgnoreCase))
        {
            yield return CalibrationKind.MagnetometerCalibration;
            yield return CalibrationKind.NoiseEstimation;
        }
        else if (device.DeviceType is "Pressure" or "Depth")
        {
            yield return CalibrationKind.PressureOffset;
            yield return CalibrationKind.NoiseEstimation;
        }
        else if (string.Equals(device.DeviceType, "Gps", StringComparison.OrdinalIgnoreCase))
        {
            yield return CalibrationKind.SensorTimeOffset;
        }
    }

    private static double MaxHoldout(CalibrationKind kind) => kind switch
    {
        CalibrationKind.ImuBias => 0.03,
        CalibrationKind.AccelerometerOffset => 0.15,
        CalibrationKind.MagnetometerCalibration => 2.0,
        CalibrationKind.PressureOffset => 8.0,
        CalibrationKind.SensorTimeOffset => 0.02,
        CalibrationKind.CoordinateAlignment => 0.25,
        CalibrationKind.NoiseEstimation => 0.50,
        CalibrationKind.DriftEstimation => 0.08,
        _ => 1.0
    };
}

internal static class DiscoveryJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };
}
