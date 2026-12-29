using System.Text.Json;

namespace Hydronom.Discovery;

public sealed class DiscoverySession
{
    public const int DefaultSeed = 20261229;

    private readonly CalibrationEngine _calibration = new();
    private readonly CalibrationStore _store = new();
    private readonly DiscoveryEngine _discovery = new();
    private DiscoverySessionState _state = new();

    public DiscoverySessionState State => _state with { CalibrationHistory = _store.History.ToArray() };

    public static string DefaultRecordedHydroLinkPath()
    {
        string baseDir = AppContext.BaseDirectory;
        string candidate = Path.Combine(baseDir, "Fixtures", "recorded-hydrolink-capability.json");
        if (File.Exists(candidate))
            return candidate;
        return Path.Combine("src", "Hydronom.Discovery", "Fixtures", "recorded-hydrolink-capability.json");
    }

    public DiscoverySessionState DiscoverSimulated(string scenario, int seed, string? recordedHydroLinkPath = null)
    {
        recordedHydroLinkPath ??= DefaultRecordedHydroLinkPath();
        var bus = SimulatedCatalog.CreateBus(scenario, recordedHydroLinkPath);
        var result = _discovery.Discover(bus, SimulatedCatalog.ExpectedDefaultSensors);
        _store.Load(Array.Empty<CalibrationRecord>());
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
            .Where(r => r.DeviceIdentity is not null && r.IdentityStatus == IdentityStatus.Identified)
            .Where(r => inventoryKey is null || r.InventoryKey == inventoryKey)
            .ToArray();

        var produced = new List<CalibrationRecord>();
        foreach (var device in targets)
        {
            foreach (var kind in KindsFor(device))
            {
                var request = BuildRequest(device, kind, truth, seed);
                int version = _store.NextVersion(device.InventoryKey, kind);
                string? previous = _store.LatestRecordId(device.InventoryKey, kind);
                var candidate = _calibration.Estimate(request, version, previous);
                _store.Add(candidate);
                produced.Add(candidate);
            }
        }

        _state = State;
        return produced;
    }

    public IReadOnlyList<CalibrationRecord> EvaluateCandidates(DateTimeOffset? nowUtc = null)
    {
        var now = nowUtc ?? DateTimeOffset.UnixEpoch.AddYears(56);
        var updated = new List<CalibrationRecord>();
        foreach (var record in _store.History.Where(r => r.State == CalibrationRecordState.Candidate).ToArray())
        {
            double maxQuality = MaxHoldout(record.Kind);
            var evaluated = _calibration.Evaluate(record, record.QualityMetric, maxQuality);
            Replace(record.RecordId, evaluated);
            if (evaluated.State == CalibrationRecordState.Validated)
            {
                try
                {
                    evaluated = _store.Activate(evaluated.RecordId, now);
                }
                catch (InvalidOperationException)
                {
                    // Leave validated if activation is refused.
                }
            }

            updated.Add(evaluated);
        }

        _store.ExpireStale(now);
        RefreshInventoryCalibrationStatus();
        _state = State;
        return updated;
    }

    public CalibrationRecord Rollback(string inventoryKey, CalibrationKind kind, DateTimeOffset? nowUtc = null)
    {
        var restored = _store.Rollback(inventoryKey, kind, nowUtc ?? DateTimeOffset.UnixEpoch.AddYears(56));
        RefreshInventoryCalibrationStatus();
        _state = State;
        return restored;
    }

    public void ApplyReplacementScenario(int seed)
    {
        var previous = _state.Inventory
            .Where(r => !string.IsNullOrWhiteSpace(r.MountId))
            .GroupBy(r => r.MountId!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var history = _store.History.ToArray();
        int previousSeed = _state.Seed;
        string recorded = DefaultRecordedHydroLinkPath();
        var bus = SimulatedCatalog.CreateBus("replaced-device", recorded);
        var result = _discovery.Discover(bus, SimulatedCatalog.ExpectedDefaultSensors);
        _store.Load(history);
        _state = new DiscoverySessionState
        {
            Seed = seed == 0 ? previousSeed : seed,
            Scenario = "replaced-device",
            DiscoveredUtc = DateTimeOffset.UnixEpoch.AddSeconds(seed),
            Inventory = result.Inventory,
            MissingExpectedSensors = result.MissingExpectedSensors,
            CalibrationHistory = history,
            Notes = new[] { "Device replacement re-scan; previous calibration history retained until identity checks expire it." }
        };

        foreach (var record in _state.Inventory)
        {
            if (record.MountId is null)
                continue;
            if (previous.TryGetValue(record.MountId, out var old) &&
                !string.Equals(old.DeviceIdentity, record.DeviceIdentity, StringComparison.Ordinal))
            {
                _store.InvalidateForIdentityChange(old.InventoryKey, record.DeviceIdentity);
            }
        }

        RefreshInventoryCalibrationStatus();
        _state = State;
    }

    public void Save(string stateDir)
    {
        Directory.CreateDirectory(stateDir);
        var json = JsonSerializer.Serialize(State, DiscoveryJson.Options);
        File.WriteAllText(Path.Combine(stateDir, "session.json"), json);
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

    private static CalibrationRequest BuildRequest(HardwareInventoryRecord device, CalibrationKind kind, SyntheticCalibrationTruth truth, int seed)
    {
        var (sensorEvents, referenceEvents) = SyntheticMeasurements.TimeEvents(truth);
        return new CalibrationRequest
        {
            Kind = kind,
            DeviceIdentity = device.DeviceIdentity!,
            InventoryKey = device.InventoryKey,
            Seed = seed,
            GyroSamples = SyntheticMeasurements.GyroWindow(truth),
            AccelPoses = SyntheticMeasurements.SixFace(truth),
            MagSamples = SyntheticMeasurements.MagnetometerSweep(truth),
            PressureSamples = SyntheticMeasurements.PressureWindow(truth),
            PressureReferencePa = truth.PressureReferencePa,
            SensorEvents = sensorEvents,
            ReferenceEvents = referenceEvents,
            AlignmentGravity = SyntheticMeasurements.AlignmentGravity(truth),
            AlignmentMagBody = new Vector3(1, 0, 0),
            AlignmentMagSensor = new Vector3(1, 0, 0),
            NoiseSamples = SyntheticMeasurements.NoiseWindow(truth),
            DriftSamples = SyntheticMeasurements.DriftWindow(truth)
        };
    }

    private static double MaxHoldout(CalibrationKind kind) => kind switch
    {
        CalibrationKind.ImuBias => 0.02,
        CalibrationKind.AccelerometerOffset => 0.05,
        CalibrationKind.MagnetometerCalibration => 1.5,
        CalibrationKind.PressureOffset => 8.0,
        CalibrationKind.SensorTimeOffset => 0.01,
        CalibrationKind.CoordinateAlignment => 0.2,
        CalibrationKind.NoiseEstimation => 0.02,
        CalibrationKind.DriftEstimation => 0.002,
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
