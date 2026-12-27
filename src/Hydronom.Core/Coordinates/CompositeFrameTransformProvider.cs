using Hydronom.Core.Domain;

namespace Hydronom.Core.Coordinates;

/// <summary>
/// Combines an immutable <see cref="StaticFrameTree"/> (e.g., base_link -> sensor_link mounts)
/// with one or more <see cref="IDynamicFrameTransformSource"/> providers (e.g., map -> odom -> base_link)
/// while enforcing the same single-parent, acyclic, convention-safe tree invariants at resolution time.
/// </summary>
public sealed class CompositeFrameTransformProvider : IFrameTransformProvider
{
    private readonly StaticFrameTree _staticTree;
    private readonly IReadOnlyList<IDynamicFrameTransformSource> _dynamicSources;

    public CompositeFrameTransformProvider(
        StaticFrameTree staticTree,
        params IDynamicFrameTransformSource[] dynamicSources)
        : this(staticTree, (IEnumerable<IDynamicFrameTransformSource>)dynamicSources)
    {
    }

    public CompositeFrameTransformProvider(
        StaticFrameTree staticTree,
        IEnumerable<IDynamicFrameTransformSource> dynamicSources)
    {
        _staticTree = staticTree ?? throw new ArgumentNullException(nameof(staticTree));
        ArgumentNullException.ThrowIfNull(dynamicSources);
        _dynamicSources = dynamicSources.Select(src => src ?? throw new ArgumentNullException(nameof(dynamicSources))).ToArray();
    }

    public bool HasFrame(FrameId frameId)
    {
        if (!frameId.IsValid)
        {
            return false;
        }

        var (frames, _) = BuildSnapshot(atUtc: null);
        return frames.ContainsKey(frameId);
    }

    public bool TryGetFrameDescriptor(FrameId frameId, out FrameDescriptor descriptor)
    {
        if (!frameId.IsValid)
        {
            descriptor = default;
            return false;
        }

        var (frames, _) = BuildSnapshot(atUtc: null);
        return frames.TryGetValue(frameId, out descriptor);
    }

    public bool TryGetTransform(
        FrameId targetFrame,
        FrameId sourceFrame,
        out RigidTransform3D targetFromSource,
        DateTime? atUtc = null)
    {
        var (frames, edges) = BuildSnapshot(atUtc);
        if (!StaticFrameTree.TryResolveInternal(frames, edges, targetFrame, sourceFrame, atUtc, out var result, out _))
        {
            targetFromSource = default;
            return false;
        }

        targetFromSource = result.TargetFromSource;
        return true;
    }

    public RigidTransform3D GetTransform(
        FrameId targetFrame,
        FrameId sourceFrame,
        DateTime? atUtc = null)
    {
        return ResolveTransform(targetFrame, sourceFrame, atUtc).TargetFromSource;
    }

    public FramedTransformResult ResolveTransform(
        FrameId targetFrame,
        FrameId sourceFrame,
        DateTime? atUtc = null)
    {
        var (frames, edges) = BuildSnapshot(atUtc);
        if (StaticFrameTree.TryResolveInternal(frames, edges, targetFrame, sourceFrame, atUtc, out var result, out var failure))
        {
            return result;
        }

        throw failure!;
    }

    public Vec3 TransformPoint(
        Vec3 pointInSourceM,
        FrameId sourceFrame,
        FrameId targetFrame,
        DateTime? atUtc = null)
    {
        SiUnits.EnsureFinite(pointInSourceM, nameof(pointInSourceM));
        return GetTransform(targetFrame, sourceFrame, atUtc).TransformPoint(pointInSourceM);
    }

    public Vec3 TransformVector(
        Vec3 vectorInSource,
        FrameId sourceFrame,
        FrameId targetFrame,
        DateTime? atUtc = null)
    {
        SiUnits.EnsureFinite(vectorInSource, nameof(vectorInSource));
        return GetTransform(targetFrame, sourceFrame, atUtc).TransformVector(vectorInSource);
    }

    private (Dictionary<FrameId, FrameDescriptor> Frames, Dictionary<FrameId, FrameTransformEdge> Edges) BuildSnapshot(DateTime? atUtc)
    {
        if (atUtc is { } ts && (ts == default || ts.Kind != DateTimeKind.Utc))
        {
            throw new ArgumentException("Query timestamp atUtc must be non-default UTC when provided.", nameof(atUtc));
        }

        var frames = new Dictionary<FrameId, FrameDescriptor>();
        var edges = new Dictionary<FrameId, FrameTransformEdge>();

        foreach (var frameId in _staticTree.Frames)
        {
            if (_staticTree.TryGetFrameDescriptor(frameId, out var desc))
            {
                frames[frameId] = desc;
            }
        }

        foreach (var edge in _staticTree.Edges)
        {
            edges[edge.ChildFrame] = edge;
        }

        foreach (var source in _dynamicSources)
        {
            var dynamicEdges = source.GetDynamicEdges(atUtc) ?? Array.Empty<FrameTransformEdge>();
            foreach (var edge in dynamicEdges)
            {
                ArgumentNullException.ThrowIfNull(edge);
                edge.ValidateCommon();
                if (edge.IsStatic)
                {
                    throw new InvalidOperationException(
                        $"Dynamic transform source emitted static edge '{edge.ParentFrame} -> {edge.ChildFrame}'. Set IsStatic = false.");
                }

                StaticFrameTree.AddEdgeChecked(frames, edges, edge);
            }
        }

        return (frames, edges);
    }
}
