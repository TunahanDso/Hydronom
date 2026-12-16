using Hydronom.Core.World.Diagnostics;
using Hydronom.Core.World.Models;

namespace Hydronom.Runtime.World.Runtime;

/// <summary>Frozen content and diagnostics from one atomic publication.</summary>
public sealed class RuntimeWorldSnapshot
{
    private readonly HydronomWorldObject[] _objects;
    private readonly HydronomWorldObject[] _active;
    public long Revision { get; }
    public WorldDiagnostics Diagnostics { get; }

    // Store-owned records are never mutated after publication. Read APIs detach mutable tags.
    internal RuntimeWorldSnapshot(long revision, DateTimeOffset updatedUtc, IEnumerable<HydronomWorldObject> objects)
    {
        Revision = revision;
        _objects = objects.OrderBy(x => x.Layer, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Id, StringComparer.OrdinalIgnoreCase).ToArray();
        _active = _objects.Where(x => x.IsActive)
            .OrderBy(x => x.Id, StringComparer.OrdinalIgnoreCase).ToArray();
        Diagnostics = new WorldDiagnostics
        {
            ObjectCount = _objects.Length,
            ActiveObjectCount = _active.Length,
            BlockingObjectCount = _active.Count(x => x.IsObstacleLike),
            UpdatedUtc = updatedUtc
        };
    }

    public IReadOnlyList<HydronomWorldObject> Objects => Array.AsReadOnly(_objects.Select(Copy).ToArray());
    public IReadOnlyList<HydronomWorldObject> ActiveObjects => Array.AsReadOnly(_active.Select(Copy).ToArray());

    internal static HydronomWorldObject Copy(HydronomWorldObject obj) =>
        obj with { Tags = new Dictionary<string, string>(obj.Tags, StringComparer.OrdinalIgnoreCase) };
}
