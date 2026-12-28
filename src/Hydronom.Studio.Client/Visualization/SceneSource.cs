using Hydronom.Contracts;
using Hydronom.Studio.Client.Projects;

namespace Hydronom.Studio.Client.Visualization;

/// <summary>What a viewport draws now. <see cref="TrailVersion"/> changes only when the trail does.</summary>
public sealed record StudioSceneFrame(byte[] SceneUtf8, double DisplaySeconds, long TrailVersion, double[] Trail, SilObservationV1? Sample)
{
    /// <summary>What a tracking camera follows. A preview has a vehicle to look at although it has no observation.</summary>
    public CameraSubject? Subject { get; init; } = Sample is { } s ? new(s.Position.X, s.Position.Y, s.Position.Z, s.YawDeg, DisplaySeconds) : null;
}

/// <summary>A point that the operator can see, pick and, when <paramref name="CanMove"/> is set, drag over its horizontal plane.</summary>
public sealed record SceneHandle(string Id, double X, double Y, double Z, string Label, bool Selected, bool CanMove);

/// <summary>Supplies one viewport with its scene, camera and editable points. Used from the UI thread.</summary>
public interface ISceneSource
{
    ViewportCamera Camera { get; }
    ViewportAtmosphere Atmosphere { get; }
    ViewportLayers Layers { get; }
    /// <summary>Vehicle geometry. A new array means that the geometry changed.</summary>
    byte[]? VehicleModel { get; }
    /// <summary>Shown instead of a picture while there is no scene.</summary>
    string EmptyText { get; }
    StudioSceneFrame? NextFrame();

    IReadOnlyList<SceneHandle> Handles => [];
    /// <summary>A click beside every handle calls <see cref="Place"/>.</summary>
    bool CanPlace => false;
    void SelectHandle(string id) { }
    void MoveHandle(string id, PlanarPoint to) { }
    void Place(PlanarPoint at) { }
}
