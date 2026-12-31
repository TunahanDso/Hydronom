using Hydronom.Contracts;

namespace HydronomOps.Gateway.Services.State;

/// <summary>Last accepted state of a joint operation, by vehicle id. Separate from the state of a single Runtime.</summary>
public sealed class GatewayFleetStore
{
    private readonly object _lock = new();
    private FleetStatusV1? _status;
    private DateTimeOffset? _received;
    private long _lines, _rejected;
    private bool _connected;

    public void SetConnected(bool connected) { lock (_lock) _connected = connected; }
    public void Reject() { lock (_lock) _rejected++; }

    /// <summary>Takes a state unless it is incomplete, names a vehicle twice, or is older than the one of the same run that is here.</summary>
    public bool TryAccept(FleetStatusV1? status, DateTimeOffset now)
    {
        lock (_lock)
        {
            bool sound = status is { RunId.Length: > 0, Vehicles.Length: > 0, Tasks: not null, Candidates: not null, Links: not null } && double.IsFinite(status.SimS)
                && status.Vehicles.All(v => !string.IsNullOrWhiteSpace(v?.Id)) && status.Vehicles.Select(v => v.Id).Distinct(StringComparer.Ordinal).Count() == status.Vehicles.Length
                && !(_status?.RunId == status.RunId && status.SimS < _status.SimS);
            if (!sound) { _rejected++; return false; }
            (_status, _received, _lines) = (status, now, _lines + 1);
            return true;
        }
    }

    public FleetStatusViewV1 View(DateTimeOffset now) { lock (_lock) return new(now, _connected, _received, _lines, _rejected, _status); }
}
