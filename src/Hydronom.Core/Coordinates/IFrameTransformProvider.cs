using Hydronom.Core.Domain;

namespace Hydronom.Core.Coordinates;

/// <summary>
/// Read-only coordinate frame transform lookup contract shared across Core, Runtime, Simulation,
/// sensors, fusion, planning, and visualization bridges.
///
/// Designed to support both immutable static mount trees (<see cref="StaticFrameTree"/>) and
/// time-varying dynamic vehicle poses (map -> odom -> base_link) via <see cref="IDynamicFrameTransformSource"/>.
/// </summary>
public interface IFrameTransformProvider
{
    bool HasFrame(FrameId frameId);

    bool TryGetFrameDescriptor(FrameId frameId, out FrameDescriptor descriptor);

    bool TryGetTransform(
        FrameId targetFrame,
        FrameId sourceFrame,
        out RigidTransform3D targetFromSource,
        DateTime? atUtc = null);

    RigidTransform3D GetTransform(
        FrameId targetFrame,
        FrameId sourceFrame,
        DateTime? atUtc = null);

    FramedTransformResult ResolveTransform(
        FrameId targetFrame,
        FrameId sourceFrame,
        DateTime? atUtc = null);

    Vec3 TransformPoint(
        Vec3 pointInSourceM,
        FrameId sourceFrame,
        FrameId targetFrame,
        DateTime? atUtc = null);

    Vec3 TransformVector(
        Vec3 vectorInSource,
        FrameId sourceFrame,
        FrameId targetFrame,
        DateTime? atUtc = null);
}

/// <summary>
/// Extensibility hook for time-varying dynamic frame edges (e.g. map -> odom, odom -> base_link)
/// so moving vehicle poses are never modeled as static transforms.
/// </summary>
public interface IDynamicFrameTransformSource
{
    /// <summary>
    /// Returns the dynamic directed edges active at <paramref name="atUtc"/> (or latest when null).
    /// Each returned edge must have <see cref="FrameTransformEdge.IsStatic"/> equal to <c>false</c>.
    /// </summary>
    IReadOnlyList<FrameTransformEdge> GetDynamicEdges(DateTime? atUtc = null);
}
