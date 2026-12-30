using Hydronom.Contracts;

namespace Hydronom.FleetSim.Evaluation;

/// <summary>Observed health transitions only. A missing reading cannot close an outage.</summary>
public sealed class SensorRecoveryAudit
{
    public sealed record Outage(string Vehicle, string Kind, double LostS, double? RecoveryS);
    private readonly Dictionary<(string Vehicle, string Kind), int> _open = new();
    private readonly HashSet<(string Vehicle, string Kind)> _healthy = [];
    public List<Outage> Episodes { get; } = [];

    public void Observe(string vehicle, double now, IEnumerable<string> reports)
    {
        foreach (var report in reports)
        {
            var fields = report.Split(':', 2);
            if (fields.Length != 2) continue;
            var key = (vehicle, fields[0]);
            switch (fields[1].ToLowerInvariant())
            {
                case "healthy":
                    _healthy.Add(key);
                    if (_open.Remove(key, out int index))
                        Episodes[index] = Episodes[index] with { RecoveryS = now - Episodes[index].LostS };
                    break;
                case "stale": case "offline": case "faulted":
                    if (_healthy.Remove(key))
                    {
                        _open[key] = Episodes.Count;
                        Episodes.Add(new(vehicle, fields[0], now, null));
                    }
                    break;
            }
        }
    }
}

/// <summary>Observer only. Never feeds execution telemetry into the allocation path.</summary>
public sealed class ExecutionAudit
{
    private readonly Dictionary<string, long> _highest = new();
    private readonly Dictionary<string, (string Vehicle, long Revision, double End)> _last = new();
    private readonly HashSet<(string, string, long)> _seen = [];
    private HashSet<(string, string, long)> _running = [];
    private HashSet<string> _ongoing = [];
    public List<Incident> Incidents { get; } = [];
    public sealed record Incident(double At, string Kind, string Task, string Vehicle, long Revision, double? GapS = null);

    public void Sample(double now, double dt, IEnumerable<FleetExecutionV1> executing,
        IReadOnlyDictionary<string, (string? Owner, long Revision)> ground, ISet<string> reconnected)
    {
        var active = executing.Where(x => !x.Task.StartsWith("local:", StringComparison.Ordinal)).ToArray();
        var running = active.Select(x => (x.Vehicle, x.Task, x.Revision)).ToHashSet();
        var current = new HashSet<string>();
        void Count(string kind, FleetExecutionV1 x)
        {
            string key = kind switch
            {
                "MultipleVehicles" => kind + "/" + x.Task,
                "MultipleTasks" => kind + "/" + x.Vehicle,
                _ => $"{kind}/{x.Vehicle}/{x.Task}/{x.Revision}"
            };
            if (current.Add(key) && !_ongoing.Contains(key)) Incidents.Add(new(now, kind, x.Task, x.Vehicle, x.Revision));
        }
        foreach (var group in active.GroupBy(x => x.Vehicle))
            if (group.Select(x => x.Task).Distinct().Count() > 1) Count("MultipleTasks", group.First());
        foreach (var group in active.GroupBy(x => x.Task))
        {
            var first = group.First();
            bool concurrent = group.Select(x => x.Vehicle).Distinct().Count() > 1;
            if (concurrent) Count("MultipleVehicles", first);
            long high = Math.Max(_highest.GetValueOrDefault(group.Key), group.Max(x => x.Revision));
            _highest[group.Key] = high;
            foreach (var x in group)
            {
                bool expired = x.UntilS is { } end && x.AtS >= end;
                bool mismatch = !ground.TryGetValue(x.Task, out var g) || g.Owner != x.Vehicle || g.Revision != x.Revision;
                if (expired) Count("PastDeadline", x);
                if (mismatch) Count("GroundMismatch", x);
                if (x.Revision < high) Count("RevisionRegression", x);
                if (reconnected.Contains(x.Vehicle) && (expired || mismatch || x.Revision < high))
                {
                    Count("StaleOnReconnect", x);
                    var key = (x.Vehicle, x.Task, x.Revision);
                    if (!_running.Contains(key) && _seen.Contains(key)) Count("StaleRestart", x);
                }
            }
            if (concurrent) { _last.Remove(group.Key); continue; }
            if (_last.TryGetValue(group.Key, out var prior) && prior.Vehicle != first.Vehicle)
                Incidents.Add(new(now, "Handover", group.Key, first.Vehicle, first.Revision, Math.Max(0, now - dt - prior.End)));
            _last[group.Key] = (first.Vehicle, first.Revision, now);
        }
        _seen.UnionWith(running);
        _running = running;
        _ongoing = current;
    }
}
