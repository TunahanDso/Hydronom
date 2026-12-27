using Hydronom.Core.Domain;

namespace Hydronom.Core.Coordinates;

/// <summary>
/// Directed parent -> child rigid transform edge in a coordinate frame tree.
///
/// <see cref="ParentFromChild"/> maps points/vectors from <see cref="ChildFrame"/> into <see cref="ParentFrame"/>:
///   p_parent = ParentFromChild.TransformPoint(p_child)
/// </summary>
public sealed record FrameTransformEdge(
    FrameId ParentFrame,
    FrameId ChildFrame,
    RigidTransform3D ParentFromChild,
    CoordinateConvention ParentConvention = CoordinateConvention.Unknown,
    CoordinateConvention ChildConvention = CoordinateConvention.Unknown,
    bool IsStatic = true,
    bool AllowsConventionChange = false,
    DateTime? TimestampUtc = null)
{
    public void ValidateForStaticTree()
    {
        ValidateCommon();

        if (!IsStatic)
        {
            throw new InvalidOperationException(
                $"Dynamic edge '{ParentFrame} -> {ChildFrame}' cannot be stored in StaticFrameTree. " +
                "Time-varying poses must be supplied through IDynamicFrameTransformSource.");
        }
    }

    public void ValidateCommon()
    {
        if (!ParentFrame.IsValid)
        {
            throw new ArgumentException("ParentFrame must be a valid FrameId.", nameof(ParentFrame));
        }

        if (!ChildFrame.IsValid)
        {
            throw new ArgumentException("ChildFrame must be a valid FrameId.", nameof(ChildFrame));
        }

        if (ParentFrame == ChildFrame)
        {
            throw new InvalidOperationException(
                $"Self-referential frame edge '{ParentFrame} -> {ChildFrame}' is not allowed.");
        }

        if (!ParentFromChild.IsValid)
        {
            throw new ArgumentException(
                $"Edge '{ParentFrame} -> {ChildFrame}' has an invalid or non-finite RigidTransform3D.",
                nameof(ParentFromChild));
        }

        if (!Enum.IsDefined(ParentConvention) || !Enum.IsDefined(ChildConvention))
        {
            throw new ArgumentException(
                $"Edge '{ParentFrame} -> {ChildFrame}' has an undefined CoordinateConvention.");
        }

        if (!AllowsConventionChange &&
            !CoordinateConventionRules.AreDirectlyCompatible(ParentConvention, ChildConvention))
        {
            throw new InvalidOperationException(
                $"Edge '{ParentFrame} ({ParentConvention}) -> {ChildFrame} ({ChildConvention})' mixes incompatible coordinate conventions. " +
                "Provide an explicit conversion transform and set AllowsConventionChange = true.");
        }

        if (TimestampUtc is { } ts && (ts == default || ts.Kind != DateTimeKind.Utc))
        {
            throw new ArgumentException(
                $"Edge '{ParentFrame} -> {ChildFrame}' timestamp must be non-default UTC when provided.",
                nameof(TimestampUtc));
        }
    }
}

/// <summary>
/// Result of resolving a transform path between two frames in an <see cref="IFrameTransformProvider"/>.
/// </summary>
public sealed record FramedTransformResult(
    FrameId TargetFrame,
    FrameId SourceFrame,
    RigidTransform3D TargetFromSource,
    bool IncludesDynamicEdges,
    DateTime? ResolvedAtUtc,
    IReadOnlyList<FrameId> Path);

/// <summary>
/// Explicit frame-qualified 3D vector measurement carrying originating frame, axis convention, and SI unit.
/// </summary>
public readonly record struct FramedVector3(
    FrameId Frame,
    CoordinateConvention Convention,
    Vec3 Value,
    string Unit,
    DateTime? TimestampUtc = null)
{
    public bool IsValid =>
        Frame.IsValid &&
        CoordinateConventionRules.IsDefinedRightHanded(Convention) &&
        double.IsFinite(Value.X) &&
        double.IsFinite(Value.Y) &&
        double.IsFinite(Value.Z) &&
        !string.IsNullOrWhiteSpace(Unit) &&
        (TimestampUtc is null || (TimestampUtc.Value != default && TimestampUtc.Value.Kind == DateTimeKind.Utc));
}
