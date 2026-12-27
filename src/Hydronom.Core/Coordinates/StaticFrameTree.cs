using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Sensors;

namespace Hydronom.Core.Coordinates;

/// <summary>
/// Immutable, thread-safe, single-parent, acyclic static coordinate frame tree.
///
/// Concurrency &amp; mutability boundary:
/// - Constructed via <see cref="Builder"/> or <see cref="Create(IEnumerable{FrameTransformEdge})"/>.
/// - Once constructed, all internal dictionaries are never mutated; concurrent reads from
///   multiple threads are lock-free and deterministic.
/// - Dynamic time-varying edges (e.g., odom -> base_link) are explicitly rejected here; combine
///   a <see cref="StaticFrameTree"/> with an <see cref="IDynamicFrameTransformSource"/> via
///   <see cref="CompositeFrameTransformProvider"/> for full map &lt;-&gt; odom &lt;-&gt; base_link &lt;-&gt; sensor_link resolution.
/// </summary>
public sealed class StaticFrameTree : IFrameTransformProvider
{
    private readonly Dictionary<FrameId, FrameDescriptor> _frames;
    private readonly Dictionary<FrameId, FrameTransformEdge> _parentEdgeByChild;

    private StaticFrameTree(
        Dictionary<FrameId, FrameDescriptor> frames,
        Dictionary<FrameId, FrameTransformEdge> parentEdgeByChild)
    {
        _frames = frames;
        _parentEdgeByChild = parentEdgeByChild;
    }

    public static StaticFrameTree Empty { get; } = new(
        new Dictionary<FrameId, FrameDescriptor>(),
        new Dictionary<FrameId, FrameTransformEdge>());

    public int FrameCount => _frames.Count;

    public int EdgeCount => _parentEdgeByChild.Count;

    public IReadOnlyCollection<FrameId> Frames => _frames.Keys;

    public IReadOnlyCollection<FrameTransformEdge> Edges => _parentEdgeByChild.Values;

    public static StaticFrameTree Create(IEnumerable<FrameTransformEdge> edges)
    {
        ArgumentNullException.ThrowIfNull(edges);
        var builder = new Builder();
        foreach (var edge in edges)
        {
            builder.AddEdge(edge);
        }

        return builder.Build();
    }

    /// <summary>
    /// Builds a static body-mounted sensor frame tree rooted at <see cref="FrameId.BaseLink"/>
    /// (<see cref="SiUnits.CanonicalBodyConvention"/>) from a <see cref="VehicleProfile"/>.
    /// </summary>
    public static StaticFrameTree FromVehicleProfile(VehicleProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return FromSensorProfile(profile.Sensors);
    }

    /// <summary>
    /// Builds a static body-mounted sensor frame tree rooted at <see cref="FrameId.BaseLink"/>
    /// (<see cref="SiUnits.CanonicalBodyConvention"/>) from a <see cref="VehicleSensorProfile"/>.
    /// </summary>
    public static StaticFrameTree FromSensorProfile(VehicleSensorProfile sensorProfile)
    {
        ArgumentNullException.ThrowIfNull(sensorProfile);

        var builder = new Builder();
        builder.RegisterFrame(FrameId.BaseLink, SiUnits.CanonicalBodyConvention);

        foreach (var mount in sensorProfile.ActiveSensors)
        {
            var sensorFrame = FrameId.Parse(mount.Id);
            var baseFromSensor = RigidTransform3D.FromTranslationAndRpyDeg(
                mount.PositionM,
                mount.RotationDeg.X,
                mount.RotationDeg.Y,
                mount.RotationDeg.Z);

            builder.AddStaticTransform(
                parentFrame: FrameId.BaseLink,
                childFrame: sensorFrame,
                parentFromChild: baseFromSensor,
                parentConvention: SiUnits.CanonicalBodyConvention,
                childConvention: SiUnits.CanonicalBodyConvention);
        }

        return builder.Build();
    }

    public bool HasFrame(FrameId frameId) => frameId.IsValid && _frames.ContainsKey(frameId);

    public bool TryGetFrameDescriptor(FrameId frameId, out FrameDescriptor descriptor)
    {
        if (frameId.IsValid && _frames.TryGetValue(frameId, out descriptor))
        {
            return true;
        }

        descriptor = default;
        return false;
    }

    public bool TryGetParentEdge(FrameId childFrame, out FrameTransformEdge edge)
    {
        if (childFrame.IsValid && _parentEdgeByChild.TryGetValue(childFrame, out edge!))
        {
            return true;
        }

        edge = default!;
        return false;
    }

    public bool TryGetTransform(
        FrameId targetFrame,
        FrameId sourceFrame,
        out RigidTransform3D targetFromSource,
        DateTime? atUtc = null)
    {
        if (!TryResolveInternal(_frames, _parentEdgeByChild, targetFrame, sourceFrame, atUtc, out var result, out _))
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
        if (TryResolveInternal(_frames, _parentEdgeByChild, targetFrame, sourceFrame, atUtc, out var result, out var failure))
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
        var transform = GetTransform(targetFrame, sourceFrame, atUtc);
        return transform.TransformPoint(pointInSourceM);
    }

    public Vec3 TransformVector(
        Vec3 vectorInSource,
        FrameId sourceFrame,
        FrameId targetFrame,
        DateTime? atUtc = null)
    {
        SiUnits.EnsureFinite(vectorInSource, nameof(vectorInSource));
        var transform = GetTransform(targetFrame, sourceFrame, atUtc);
        return transform.TransformVector(vectorInSource);
    }

    internal static bool TryResolveInternal(
        IReadOnlyDictionary<FrameId, FrameDescriptor> frames,
        IReadOnlyDictionary<FrameId, FrameTransformEdge> parentEdgeByChild,
        FrameId targetFrame,
        FrameId sourceFrame,
        DateTime? atUtc,
        out FramedTransformResult result,
        out Exception? failure)
    {
        result = default!;
        failure = null;

        if (atUtc is { } ts && (ts == default || ts.Kind != DateTimeKind.Utc))
        {
            failure = new ArgumentException("Query timestamp atUtc must be non-default UTC when provided.", nameof(atUtc));
            return false;
        }

        if (!targetFrame.IsValid || !frames.ContainsKey(targetFrame))
        {
            failure = new KeyNotFoundException($"Unknown target coordinate frame '{targetFrame}'.");
            return false;
        }

        if (!sourceFrame.IsValid || !frames.ContainsKey(sourceFrame))
        {
            failure = new KeyNotFoundException($"Unknown source coordinate frame '{sourceFrame}'.");
            return false;
        }

        if (targetFrame == sourceFrame)
        {
            result = new FramedTransformResult(
                TargetFrame: targetFrame,
                SourceFrame: sourceFrame,
                TargetFromSource: RigidTransform3D.Identity,
                IncludesDynamicEdges: false,
                ResolvedAtUtc: atUtc,
                Path: new[] { sourceFrame });
            return true;
        }

        // Collect ancestor chain from source to its root: [source, parent(source), ..., root_source]
        var sourceAncestors = BuildAncestorChain(sourceFrame, parentEdgeByChild);
        var sourceAncestorIndex = new Dictionary<FrameId, int>(sourceAncestors.Count);
        for (int i = 0; i < sourceAncestors.Count; i++)
        {
            sourceAncestorIndex[sourceAncestors[i]] = i;
        }

        // Walk up from target until hitting the lowest common ancestor (LCA).
        var targetToLca = new List<FrameId>();
        var current = targetFrame;
        int lcaSourceIndex = -1;
        while (true)
        {
            targetToLca.Add(current);
            if (sourceAncestorIndex.TryGetValue(current, out lcaSourceIndex))
            {
                break;
            }

            if (!parentEdgeByChild.TryGetValue(current, out var edge))
            {
                failure = new InvalidOperationException(
                    $"Coordinate frames '{sourceFrame}' and '{targetFrame}' are disconnected (no common ancestor).");
                return false;
            }

            current = edge.ParentFrame;
        }

        // 1. Compose up from source to LCA: T_lca_source = T_lca_p_{k-1} * ... * T_{p1}_source
        var lcaFromSource = RigidTransform3D.Identity;
        bool hasDynamic = false;
        var path = new List<FrameId>(lcaSourceIndex + targetToLca.Count);
        for (int i = 0; i < lcaSourceIndex; i++)
        {
            var child = sourceAncestors[i];
            path.Add(child);
            var edge = parentEdgeByChild[child];
            if (!edge.IsStatic)
            {
                hasDynamic = true;
            }

            lcaFromSource = edge.ParentFromChild.Compose(lcaFromSource);
        }

        var lcaFrame = sourceAncestors[lcaSourceIndex];
        path.Add(lcaFrame);

        // 2. Compose down from LCA to target using inverse of each parent->child edge:
        //    T_target_lca = T_target_{parent(target)} * ... * T_{child_of_lca}_lca
        //    where T_child_parent = (T_parent_child)^{-1}
        var targetFromLca = RigidTransform3D.Identity;
        for (int i = targetToLca.Count - 2; i >= 0; i--)
        {
            var child = targetToLca[i];
            path.Add(child);
            var edge = parentEdgeByChild[child];
            if (!edge.IsStatic)
            {
                hasDynamic = true;
            }

            targetFromLca = edge.ParentFromChild.Inverse().Compose(targetFromLca);
        }

        var targetFromSource = targetFromLca.Compose(lcaFromSource);
        result = new FramedTransformResult(
            TargetFrame: targetFrame,
            SourceFrame: sourceFrame,
            TargetFromSource: targetFromSource,
            IncludesDynamicEdges: hasDynamic,
            ResolvedAtUtc: atUtc,
            Path: path);
        return true;
    }

    private static List<FrameId> BuildAncestorChain(
        FrameId start,
        IReadOnlyDictionary<FrameId, FrameTransformEdge> parentEdgeByChild)
    {
        var chain = new List<FrameId> { start };
        var visited = new HashSet<FrameId> { start };
        var current = start;

        while (parentEdgeByChild.TryGetValue(current, out var edge))
        {
            current = edge.ParentFrame;
            if (!visited.Add(current))
            {
                throw new InvalidOperationException(
                    $"Cycle detected in coordinate frame tree involving '{current}'.");
            }

            chain.Add(current);
        }

        return chain;
    }

    internal static void RegisterFrameChecked(
        Dictionary<FrameId, FrameDescriptor> frames,
        FrameId frameId,
        CoordinateConvention convention,
        bool isDynamic)
    {
        if (!frameId.IsValid)
        {
            throw new ArgumentException("FrameId must be valid.", nameof(frameId));
        }

        if (!Enum.IsDefined(convention))
        {
            throw new ArgumentException($"Undefined coordinate convention '{convention}'.", nameof(convention));
        }

        if (frames.TryGetValue(frameId, out var existing))
        {
            if (existing.Convention != CoordinateConvention.Unknown &&
                convention != CoordinateConvention.Unknown &&
                existing.Convention != convention)
            {
                throw new InvalidOperationException(
                    $"Conflicting coordinate conventions registered for frame '{frameId}': '{existing.Convention}' vs '{convention}'.");
            }

            var resolvedConvention = existing.Convention != CoordinateConvention.Unknown
                ? existing.Convention
                : convention;
            frames[frameId] = new FrameDescriptor(frameId, resolvedConvention, existing.IsDynamic || isDynamic);
        }
        else
        {
            frames[frameId] = new FrameDescriptor(frameId, convention, isDynamic);
        }
    }

    internal static void AddEdgeChecked(
        Dictionary<FrameId, FrameDescriptor> frames,
        Dictionary<FrameId, FrameTransformEdge> parentEdgeByChild,
        FrameTransformEdge edge)
    {
        if (parentEdgeByChild.TryGetValue(edge.ChildFrame, out var existingParent))
        {
            throw new InvalidOperationException(
                $"Frame '{edge.ChildFrame}' already has parent '{existingParent.ParentFrame}'; " +
                $"single-parent frame tree rejects second parent '{edge.ParentFrame}'.");
        }

        // Cycle check: walk ancestors from ParentFrame; reaching ChildFrame means adding edge creates a cycle.
        var cursor = edge.ParentFrame;
        var seen = new HashSet<FrameId> { edge.ChildFrame };
        while (true)
        {
            if (!seen.Add(cursor))
            {
                throw new InvalidOperationException(
                    $"Adding edge '{edge.ParentFrame} -> {edge.ChildFrame}' would create a cycle in the coordinate frame tree.");
            }

            if (!parentEdgeByChild.TryGetValue(cursor, out var up))
            {
                break;
            }

            cursor = up.ParentFrame;
        }

        RegisterFrameChecked(frames, edge.ParentFrame, edge.ParentConvention, isDynamic: false);
        RegisterFrameChecked(frames, edge.ChildFrame, edge.ChildConvention, isDynamic: !edge.IsStatic);

        // Re-check convention compatibility against previously registered frame metadata.
        var parentDesc = frames[edge.ParentFrame];
        var childDesc = frames[edge.ChildFrame];
        if (!edge.AllowsConventionChange &&
            !CoordinateConventionRules.AreDirectlyCompatible(parentDesc.Convention, childDesc.Convention))
        {
            throw new InvalidOperationException(
                $"Edge '{edge.ParentFrame} ({parentDesc.Convention}) -> {edge.ChildFrame} ({childDesc.Convention})' mixes incompatible coordinate conventions. " +
                "Provide an explicit conversion transform and set AllowsConventionChange = true.");
        }

        parentEdgeByChild[edge.ChildFrame] = edge;
    }

    public sealed class Builder
    {
        private readonly Dictionary<FrameId, FrameDescriptor> _frames = new();
        private readonly Dictionary<FrameId, FrameTransformEdge> _parentEdgeByChild = new();

        public Builder RegisterFrame(
            FrameId frameId,
            CoordinateConvention convention = CoordinateConvention.Unknown)
        {
            RegisterFrameChecked(_frames, frameId, convention, isDynamic: false);
            return this;
        }

        public Builder AddStaticTransform(
            FrameId parentFrame,
            FrameId childFrame,
            RigidTransform3D parentFromChild,
            CoordinateConvention parentConvention = CoordinateConvention.Unknown,
            CoordinateConvention childConvention = CoordinateConvention.Unknown,
            bool allowsConventionChange = false)
        {
            return AddEdge(new FrameTransformEdge(
                ParentFrame: parentFrame,
                ChildFrame: childFrame,
                ParentFromChild: parentFromChild,
                ParentConvention: parentConvention,
                ChildConvention: childConvention,
                IsStatic: true,
                AllowsConventionChange: allowsConventionChange));
        }

        public Builder AddEdge(FrameTransformEdge edge)
        {
            ArgumentNullException.ThrowIfNull(edge);
            edge.ValidateForStaticTree();
            AddEdgeChecked(_frames, _parentEdgeByChild, edge);
            return this;
        }

        public StaticFrameTree Build()
        {
            return new StaticFrameTree(
                new Dictionary<FrameId, FrameDescriptor>(_frames),
                new Dictionary<FrameId, FrameTransformEdge>(_parentEdgeByChild));
        }
    }
}
