using Hydronom.Core.Domain;
using Hydronom.Core.Planning.Dynamic;
using Hydronom.Core.Time;
using Hydronom.Core.World.Diagnostics;
using Hydronom.Core.World.Models;

namespace Hydronom.Runtime.World.Runtime;

/// <summary>
/// Single simulation world store. A content revision is independent of scheduler
/// cadence; readers can retain an isolated revision while producers publish another.
/// Separates static world objects from perception-fed dynamic sensor obstacles (HYD-F05-03).
/// </summary>
public sealed class RuntimeWorldModel
{
    private readonly object _gate = new();
    private readonly ITimeSource _timeSource;
    private readonly PerceptionObstacleMap _dynamicObstacleMap = new();
    private Dictionary<string, HydronomWorldObject> _objects = new(StringComparer.OrdinalIgnoreCase);
    private RuntimeWorldSnapshot _current;
    private DateTime? _nextExpiryUtc;

    public RuntimeWorldModel(ITimeSource? timeSource = null)
    {
        _timeSource = timeSource ?? SystemTimeSource.Shared;
        _current = new(0, new DateTimeOffset(_timeSource.UtcNow, TimeSpan.Zero), Array.Empty<HydronomWorldObject>());
    }

    public ITimeSource TimeSource => _timeSource;
    public PerceptionObstacleMap DynamicObstacleMap => _dynamicObstacleMap;

    /// <summary>
    /// Publishes a sensor-observed dynamic obstacle into the perception layer and increments world revision.
    /// </summary>
    public void UpsertDynamicSensorObstacle(DynamicObstacleEntry obstacle)
    {
        _dynamicObstacleMap.UpsertDynamicObstacle(obstacle);
        lock (_gate) Publish();
    }

    // Perceived obstacles belong to the same world as charted ones. Planner, guard and analysis read only the published snapshot.
    private void Publish()
    {
        var now = _timeSource.UtcNow;
        var hazards = _dynamicObstacleMap.GetBlockingHazards(now).Where(h => !_objects.ContainsKey(h.ObstacleId)).ToArray();
        _nextExpiryUtc = hazards.Where(h => h.ExpiresUtc > now).Min(h => h.ExpiresUtc);
        _current = new RuntimeWorldSnapshot(checked(_current.Revision + 1), new DateTimeOffset(now, TimeSpan.Zero),
            _objects.Values.Concat(hazards.Select(h => new HydronomWorldObject
            {
                Id = h.ObstacleId, Kind = "obstacle", Name = h.ObstacleId, Layer = h.IsStatic ? "chart" : "perception",
                X = h.PositionWorldM.X, Y = h.PositionWorldM.Y, Z = h.PositionWorldM.Z, Radius = h.EffectiveRadiusM,
                // An expired observation says that something may be there. How it moves nobody knows any more, so nothing is predicted from it.
                VelocityX = h.ExpiresUtc > now ? h.VelocityWorldMps.X : 0, VelocityY = h.ExpiresUtc > now ? h.VelocityWorldMps.Y : 0, ObservedUtc = h.ObservedUtc, IsBlocking = true,
                Tags = new(StringComparer.OrdinalIgnoreCase) { ["observationSource"] = h.Source.ToString(), ["lifecycle"] = h.LifecycleState.ToString() }
            })));
    }

    /// <summary>
    /// Confirms an obstacle-free region via a fresh sensor sweep (never assumes expired obstacles are free).
    /// </summary>
    public int ConfirmSensorClearedRegion(
        Vec3 regionCenterWorldM,
        double clearRadiusM,
        ObstacleObservationSource source,
        DateTime observationUtc)
    {
        int cleared = _dynamicObstacleMap.RecordClearingObservation(regionCenterWorldM, clearRadiusM, source, observationUtc);
        if (cleared > 0)
        {
            lock (_gate) Publish();
        }
        return cleared;
    }

    public DateTimeOffset UpdatedUtc => Capture().Diagnostics.UpdatedUtc;
    public int Count => Capture().Diagnostics.ObjectCount;

    public RuntimeWorldSnapshot Capture()
    {
        lock (_gate)
        {
            // An expired observation stays an obstacle, but a larger one.
            if (_nextExpiryUtc is { } expiry && _timeSource.UtcNow > expiry) Publish();
            return _current;
        }
    }

    // Final synchronous host-model commit only; caller holds command, scenario and task authority first.
    internal T WithRevision<T>(Func<long, T> action)
    {
        lock (_gate) return action(_current.Revision);
    }

    public void Clear() => ReplaceAll(Array.Empty<HydronomWorldObject>());

    public void Upsert(HydronomWorldObject worldObject) => UpsertMany(new[] { worldObject });

    public void UpsertMany(IEnumerable<HydronomWorldObject> objects)
    {
        var incoming = Prepare(objects);
        lock (_gate)
        {
            var next = new Dictionary<string, HydronomWorldObject>(_objects, StringComparer.OrdinalIgnoreCase);
            foreach (var entry in incoming)
                next[entry.Key] = entry.Value;
            PublishIfChanged(next);
        }
    }

    /// <summary>Replace a complete simulation world in one publication, including removals.</summary>
    public void ReplaceAll(IEnumerable<HydronomWorldObject> objects)
    {
        var next = Prepare(objects);
        lock (_gate) PublishIfChanged(next);
    }

    public IReadOnlyList<HydronomWorldObject> Snapshot() => Capture().Objects;
    public IReadOnlyList<HydronomWorldObject> ActiveObjects() => Capture().ActiveObjects;
    public WorldDiagnostics GetDiagnostics() => Capture().Diagnostics;

    private void PublishIfChanged(Dictionary<string, HydronomWorldObject> next)
    {
        if (next.Count == _objects.Count && next.All(entry =>
                _objects.TryGetValue(entry.Key, out var old) && Equivalent(old, entry.Value)))
            return;

        _objects = next;
        Publish();
    }

    private static Dictionary<string, HydronomWorldObject> Prepare(IEnumerable<HydronomWorldObject> objects)
    {
        ArgumentNullException.ThrowIfNull(objects);
        var result = new Dictionary<string, HydronomWorldObject>(StringComparer.OrdinalIgnoreCase);
        foreach (var obj in objects)
        {
            ArgumentNullException.ThrowIfNull(obj);
            if (string.IsNullOrWhiteSpace(obj.Id) || obj.Kind is null || obj.Name is null ||
                obj.Layer is null || obj.Tags is null || !double.IsFinite(obj.X) ||
                !double.IsFinite(obj.Y) || !double.IsFinite(obj.Z) || !double.IsFinite(obj.YawDeg) ||
                !ValidSize(obj.Radius) || !ValidSize(obj.Width) || !ValidSize(obj.Height))
                throw new ArgumentException("Invalid simulation world object.", nameof(objects));

            if (!result.TryAdd(obj.Id, RuntimeWorldSnapshot.Copy(obj)))
                throw new ArgumentException($"Duplicate world object ID: {obj.Id}", nameof(objects));
        }
        return result;
    }

    private static bool ValidSize(double value) => double.IsFinite(value) && value >= 0;

    private static bool Equivalent(HydronomWorldObject left, HydronomWorldObject right) =>
        (left with { Tags = right.Tags }) == right &&
        left.Tags.Count == right.Tags.Count &&
        left.Tags.All(pair => right.Tags.TryGetValue(pair.Key, out var value) && value == pair.Value);
}
