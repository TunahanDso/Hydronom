namespace Hydronom.Runtime.Sensors.Diagnostics;

/// <summary>
/// Runtime seviyesinde aktif sensör capability görünümü.
/// Mission/Decision katmanı ileride sensör adına değil bu capability snapshot'a bakmalıdır.
/// </summary>
public readonly record struct RuntimeSensorCapabilitySnapshot(
    DateTime TimestampUtc,
    IReadOnlyList<RuntimeSensorCapabilityEntry> Capabilities,
    int CapabilityCount,
    int AvailableCount,
    int DegradedCount,
    int MissingCount,
    bool HasGlobalPosition,
    bool HasLocalPosition,
    bool HasAttitude,
    bool HasDepth,
    bool HasObstacleDetection,
    string Summary
)
{
    public static RuntimeSensorCapabilitySnapshot Empty => new(
        TimestampUtc: DateTime.UtcNow,
        Capabilities: Array.Empty<RuntimeSensorCapabilityEntry>(),
        CapabilityCount: 0,
        AvailableCount: 0,
        DegradedCount: 0,
        MissingCount: 0,
        HasGlobalPosition: false,
        HasLocalPosition: false,
        HasAttitude: false,
        HasDepth: false,
        HasObstacleDetection: false,
        Summary: "No runtime sensor capabilities."
    );

    public RuntimeSensorCapabilitySnapshot Sanitized()
    {
        var source = Capabilities;
        RuntimeSensorCapabilityEntry[] capabilities;
        if (source is null || source.Count == 0)
        {
            capabilities = Array.Empty<RuntimeSensorCapabilityEntry>();
        }
        else
        {
            int count = source.Count;
            capabilities = new RuntimeSensorCapabilityEntry[count];
            int outLen = 0;
            for (int i = 0; i < count; i++)
            {
                var item = source[i].Sanitized();
                int existingIdx = -1;
                for (int j = 0; j < outLen; j++)
                {
                    if (string.Equals(capabilities[j].Name, item.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        existingIdx = j;
                        break;
                    }
                }
                if (existingIdx < 0) capabilities[outLen++] = item;
                else if (item.Confidence > capabilities[existingIdx].Confidence) capabilities[existingIdx] = item;
            }
            if (outLen != count)
                Array.Resize(ref capabilities, outLen);
            Array.Sort(capabilities, static (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        }

        int available = 0, degraded = 0, missing = 0;
        for (int i = 0; i < capabilities.Length; i++)
        {
            switch (capabilities[i].Status)
            {
                case RuntimeSensorCapabilityStatus.Available: available++; break;
                case RuntimeSensorCapabilityStatus.Degraded: degraded++; break;
                case RuntimeSensorCapabilityStatus.Missing: missing++; break;
            }
        }

        return new RuntimeSensorCapabilitySnapshot(
            TimestampUtc: TimestampUtc == default ? DateTime.UtcNow : TimestampUtc,
            Capabilities: capabilities,
            CapabilityCount: capabilities.Length,
            AvailableCount: available,
            DegradedCount: degraded,
            MissingCount: missing,
            HasGlobalPosition: HasAvailable(capabilities, "global_position"),
            HasLocalPosition: HasAvailable(capabilities, "local_position"),
            HasAttitude: HasAvailable(capabilities, "attitude_estimation"),
            HasDepth: HasAvailable(capabilities, "depth"),
            HasObstacleDetection: HasAvailable(capabilities, "obstacle_detection"),
            Summary: string.IsNullOrWhiteSpace(Summary)
                ? BuildSummary(capabilities, available, degraded, missing)
                : Summary.Trim()
        );
    }

    public bool Has(string capabilityName, double minConfidence = 0.0)
    {
        if (string.IsNullOrWhiteSpace(capabilityName) || Capabilities is null || Capabilities.Count == 0)
            return false;

        var safeName = capabilityName.Trim();
        for (int i = 0; i < Capabilities.Count; i++)
        {
            var x = Capabilities[i];
            if (x.Status != RuntimeSensorCapabilityStatus.Missing &&
                x.Confidence >= minConfidence &&
                string.Equals(x.Name?.Trim(), safeName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public RuntimeSensorCapabilityEntry Get(string capabilityName)
    {
        if (string.IsNullOrWhiteSpace(capabilityName))
            return RuntimeSensorCapabilityEntry.Missing("capability");

        var safeName = capabilityName.Trim();
        if (Capabilities is null || Capabilities.Count == 0)
            return RuntimeSensorCapabilityEntry.Missing(safeName);

        bool found = false;
        RuntimeSensorCapabilityEntry best = default;
        for (int i = 0; i < Capabilities.Count; i++)
        {
            var x = Capabilities[i];
            if (string.Equals(x.Name?.Trim(), safeName, StringComparison.OrdinalIgnoreCase))
            {
                var s = x.Sanitized();
                if (!found || s.Confidence > best.Confidence)
                {
                    best = s;
                    found = true;
                }
            }
        }
        return found ? best : RuntimeSensorCapabilityEntry.Missing(safeName);
    }

    private static bool HasAvailable(
        IReadOnlyList<RuntimeSensorCapabilityEntry> capabilities,
        string name)
    {
        for (int i = 0; i < capabilities.Count; i++)
        {
            var x = capabilities[i];
            if (x.Status == RuntimeSensorCapabilityStatus.Available &&
                string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static string BuildSummary(
        IReadOnlyList<RuntimeSensorCapabilityEntry> capabilities,
        int available,
        int degraded,
        int missing)
    {
        if (capabilities.Count == 0)
            return "capabilities=0";

        var compact = string.Join(
            ", ",
            capabilities.Select(x => $"{x.Name}:{x.Status.ToString().ToLowerInvariant()}@{x.Confidence:F2}")
        );

        return $"capabilities={capabilities.Count}, available={available}, degraded={degraded}, missing={missing}; {compact}";
    }
}