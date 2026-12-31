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

/// <summary>Heights of the ground on a regular grid, west to east and then south to north, in world ENU metres.</summary>
public sealed record SceneGround(double MinX, double MinY, double StepM, int Columns, int Rows, float[] HeightsM);

/// <summary>
/// Land of a river basin as UTF-8 JSON: heights, cover and flow of the whole valley, and the bridges, roads and houses on it. The same object means the same land.
/// </summary>
public sealed record SceneLand(byte[] LandUtf8, byte[] WorksUtf8);

/// <summary>Text at a point of the world. <paramref name="Color"/> is an sRGB hex code for its mark; the text keeps the ink colour.</summary>
public sealed record SceneLabel(double X, double Y, double Z, string Text, string Color, bool Strong = false);

/// <summary>What a measuring click hits.</summary>
public enum MeasureTarget { None, VehicleSurface, Ground }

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
    /// <param name="add">Adds the handle to the selection, or takes it out again.</param>
    void SelectHandle(string id, bool add) { }
    void SelectHandle(string id) => SelectHandle(id, add: false);
    void MoveHandle(string id, PlanarPoint to) { }
    void Place(PlanarPoint at) { }

    SceneGizmo? Gizmo => null;
    /// <param name="amount">Metres or degrees since the axis was grabbed.</param>
    /// <param name="done">False while the operator still drags. Nothing is stored until then.</param>
    void DragGizmo(int axis, double amount, bool done) { }

    /// <summary>Geometry of the vehicles of a scene with several of them. A new list means that it changed.</summary>
    IReadOnlyList<byte[]> VehicleModels => [];
    SceneGround? Ground => null;
    /// <summary>With it the ground above is not drawn.</summary>
    SceneLand? Land => null;
    /// <summary>Rain, clouds and water level over the land, as UTF-8 JSON.</summary>
    byte[]? Weather => null;
    /// <summary>Coloured paths by slot, as UTF-8 JSON. A new array means that the slot changed.</summary>
    IReadOnlyList<byte[]> Paths => [];
    IReadOnlyList<SceneLabel> Labels => [];

    IReadOnlyList<SceneMark> Marks => [];
    MeasureTarget Measuring => MeasureTarget.None;
    void Measure(Vector3SiV1 at) { }
}
