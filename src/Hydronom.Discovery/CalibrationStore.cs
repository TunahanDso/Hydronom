namespace Hydronom.Discovery;

public sealed class CalibrationStore
{
    private readonly List<CalibrationRecord> _history = new();

    public IReadOnlyList<CalibrationRecord> History => _history;

    public void Load(IEnumerable<CalibrationRecord> records)
    {
        _history.Clear();
        _history.AddRange(records);
    }

    public CalibrationRecord Add(CalibrationRecord record)
    {
        _history.Add(record);
        return record;
    }

    public int NextVersion(string inventoryKey, CalibrationKind kind) =>
        _history.Where(r => r.InventoryKey == inventoryKey && r.Kind == kind).Select(r => r.Version).DefaultIfEmpty(0).Max() + 1;

    public string? LatestRecordId(string inventoryKey, CalibrationKind kind) =>
        _history.LastOrDefault(r => r.InventoryKey == inventoryKey && r.Kind == kind)?.RecordId;

    public CalibrationRecord Activate(string recordId, DateTimeOffset nowUtc)
    {
        int idx = IndexOf(recordId);
        var record = ExpireIfNeeded(_history[idx], nowUtc);
        _history[idx] = record;
        if (record.State == CalibrationRecordState.Expired)
            throw new InvalidOperationException("CALIBRATION_EXPIRED");
        if (record.State is not (CalibrationRecordState.Validated or CalibrationRecordState.Active))
            throw new InvalidOperationException("ONLY_VALIDATED_CALIBRATION_CAN_BE_ACTIVATED");

        for (int i = 0; i < _history.Count; i++)
        {
            var other = _history[i];
            if (other.InventoryKey == record.InventoryKey &&
                other.Kind == record.Kind &&
                other.State == CalibrationRecordState.Active &&
                other.RecordId != record.RecordId)
            {
                _history[i] = other with { State = CalibrationRecordState.Validated, Reason = "SUPERSEDED_BY_NEWER_ACTIVE" };
            }
        }

        var activated = record with { State = CalibrationRecordState.Active, Reason = "ACTIVATED" };
        _history[idx] = activated;
        return activated;
    }

    public CalibrationRecord Rollback(string inventoryKey, CalibrationKind kind, DateTimeOffset nowUtc)
    {
        var active = _history.LastOrDefault(r =>
            r.InventoryKey == inventoryKey && r.Kind == kind && r.State == CalibrationRecordState.Active);
        if (active is null)
            throw new InvalidOperationException("NO_ACTIVE_CALIBRATION");

        var previous = _history.LastOrDefault(r =>
            r.InventoryKey == inventoryKey &&
            r.Kind == kind &&
            r.RecordId != active.RecordId &&
            r.State is CalibrationRecordState.Validated or CalibrationRecordState.RolledBack or CalibrationRecordState.Active);

        int activeIdx = IndexOf(active.RecordId);
        _history[activeIdx] = active with { State = CalibrationRecordState.RolledBack, Reason = "ROLLED_BACK" };

        if (previous is null)
            throw new InvalidOperationException("NO_PREVIOUS_CALIBRATION");

        previous = ExpireIfNeeded(previous, nowUtc);
        if (previous.State == CalibrationRecordState.Expired)
            throw new InvalidOperationException("PREVIOUS_CALIBRATION_EXPIRED");

        int prevIdx = IndexOf(previous.RecordId);
        var restored = previous with { State = CalibrationRecordState.Active, Reason = "RESTORED_BY_ROLLBACK" };
        _history[prevIdx] = restored;
        return restored;
    }

    public void ExpireStale(DateTimeOffset nowUtc)
    {
        for (int i = 0; i < _history.Count; i++)
            _history[i] = ExpireIfNeeded(_history[i], nowUtc);
    }

    public void InvalidateForIdentityChange(string inventoryKey, string? newIdentity)
    {
        for (int i = 0; i < _history.Count; i++)
        {
            var record = _history[i];
            if (record.InventoryKey != inventoryKey)
                continue;
            if (newIdentity is null || !string.Equals(record.DeviceIdentity, newIdentity, StringComparison.Ordinal))
            {
                if (record.State is CalibrationRecordState.Active or CalibrationRecordState.Validated or CalibrationRecordState.Candidate)
                {
                    _history[i] = record with
                    {
                        State = CalibrationRecordState.Expired,
                        Reason = "HARDWARE_IDENTITY_CHANGED"
                    };
                }
            }
        }
    }

    public void InvalidateMount(string mountInventoryKeyPrefix, string? currentIdentity)
    {
        for (int i = 0; i < _history.Count; i++)
        {
            var record = _history[i];
            if (!record.InventoryKey.Contains(mountInventoryKeyPrefix, StringComparison.Ordinal) &&
                record.InventoryKey != mountInventoryKeyPrefix)
            {
                continue;
            }

            if (currentIdentity is null ||
                !string.Equals(record.DeviceIdentity, currentIdentity, StringComparison.Ordinal))
            {
                if (record.State is CalibrationRecordState.Active or CalibrationRecordState.Validated)
                {
                    _history[i] = record with
                    {
                        State = CalibrationRecordState.Expired,
                        Reason = "DEVICE_REPLACED"
                    };
                }
            }
        }
    }

    private CalibrationRecord ExpireIfNeeded(CalibrationRecord record, DateTimeOffset nowUtc)
    {
        if (record.ValidUntilUtc is not null &&
            nowUtc > record.ValidUntilUtc &&
            record.State is CalibrationRecordState.Active or CalibrationRecordState.Validated or CalibrationRecordState.Candidate)
        {
            return record with { State = CalibrationRecordState.Expired, Reason = "VALIDITY_PERIOD_ELAPSED" };
        }

        return record;
    }

    private int IndexOf(string recordId)
    {
        int idx = _history.FindIndex(r => r.RecordId == recordId);
        if (idx < 0)
            throw new InvalidOperationException($"UNKNOWN_CALIBRATION_RECORD:{recordId}");
        return idx;
    }
}
