using Hydronom.Contracts;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.ViewModels;
using Hydronom.Studio.Client.Visualization;

namespace Hydronom.Studio.Client.Fleet;

public enum FleetCamera { Fleet, Free, Top, Follow, Side, Orbit, Underwater, Onboard, Cinematic }

/// <summary>One picture of the operation with its own camera. All pictures show the same received frame.</summary>
public sealed class FleetViewport(FleetViewModel fleet, Localizer text) : ISceneSource
{
    private FleetSceneBuilder? _builder;
    private FleetFrameV1? _drawn;
    private FleetLayers _drawnLayers;
    private SceneLand? _drawnLand;
    private int _drawnFocus = -2;
    private FleetPicture? _picture;
    private double _zoom = 1, _distance;
    private bool _fresh = true;

    public ViewportCamera Camera { get; } = new();
    public FleetCamera Kind { get; private set; } = FleetCamera.Fleet;
    public int Vehicle { get; private set; }
    public FleetLayers Shown { get; set; } = FleetLayers.Default;
    /// <summary>The picture is for a film or a photo: without lines of its own and in the light of the scene.</summary>
    public ViewportAtmosphere Atmosphere { get; private set; } = new(0.1, 0, 215, 38, 30);
    public ViewportLayers Layers => ViewportLayers.Obstacles | ViewportLayers.Wake | (Shown.HasFlag(FleetLayers.Twin) ? ViewportLayers.Twin : 0) | (Shown.HasFlag(FleetLayers.SensorVolumes) ? ViewportLayers.Sensors : 0)
        | (Shown.HasFlag(FleetLayers.Thrust) ? ViewportLayers.Forces : 0) | (Shown.HasFlag(FleetLayers.Estimates) ? ViewportLayers.Estimate | ViewportLayers.Uncertainty : 0) | (Shown.HasFlag(FleetLayers.Flow) ? ViewportLayers.Flow : 0)
        | (Shown.HasFlag(FleetLayers.ClearSea) ? ViewportLayers.ClearSea : 0) | (Shown.HasFlag(FleetLayers.Grid) ? ViewportLayers.Grid : 0);
    public byte[]? VehicleModel => null;
    public IReadOnlyList<byte[]> VehicleModels => _builder?.Models ?? [];
    public SceneGround? Ground => _builder?.Ground;
    public SceneLand? Land => _builder?.Land;
    public byte[]? Weather => _picture?.Weather;
    public IReadOnlyList<byte[]> Paths => _picture?.Paths ?? [];
    public IReadOnlyList<SceneLabel> Labels => _picture?.Labels ?? [];
    public string EmptyText => fleet.State is FleetState.Starting or FleetState.Loading ? text["fleet.state." + fleet.State] : fleet.IsAvailable ? text["fleet.empty"] : text["fleet.missing"];

    public void Select(FleetCamera kind, int vehicle)
    {
        (Kind, Vehicle) = (kind, vehicle);
        double length = _builder is { } b && vehicle >= 0 && vehicle < b.Scene.Vehicles.Length ? b.LengthOf(vehicle) : 1.5;
        double half = _builder?.Scene.AreaHalfM ?? 600;
        Camera.Select(kind switch
        {
            FleetCamera.Free => ViewportCameraKind.Free, FleetCamera.Top => ViewportCameraKind.Top, FleetCamera.Follow => ViewportCameraKind.Follow, FleetCamera.Side => ViewportCameraKind.Side,
            FleetCamera.Underwater => ViewportCameraKind.Underwater, FleetCamera.Onboard => ViewportCameraKind.Onboard, FleetCamera.Cinematic => ViewportCameraKind.Cinematic, _ => ViewportCameraKind.Orbit
        }, length, 0, 0, half * 0.55);
        if (kind == FleetCamera.Free && Camera.DistanceM < 20) Camera.KeepDistance(20);
        (_zoom, _distance, _fresh, _fixed) = (1, 0, true, false);
    }

    /// <summary>Takes the view of a shot without a transition.</summary>
    public void Take(CaptureShot shot)
    {
        int vehicle = shot.Vehicle is null ? 0 : Array.FindIndex(fleet.Scene?.Vehicles ?? [], v => string.Equals(v.Id, shot.Vehicle, StringComparison.OrdinalIgnoreCase) || string.Equals(v.Name, shot.Vehicle, StringComparison.OrdinalIgnoreCase));
        if (vehicle < 0) throw new InvalidDataException($"No vehicle {shot.Vehicle} in the record");
        if (!ReferenceEquals(fleet.Builder, _builder)) (_builder, _drawn) = (fleet.Builder, null);
        Select(shot.Camera, vehicle);
        if (shot.LookAt is { } at) Camera.LookAt(at[0], at[1], at[2]);
        if (shot.Yaw is not null || shot.Pitch is not null) Camera.Aim(shot.Yaw ?? Camera.YawDeg, shot.Pitch ?? Camera.PitchDeg);
        if (shot.Distance is { } d) { Camera.KeepDistance(d); _fixed = Kind == FleetCamera.Fleet; }
        Camera.Cut();
    }

    private bool _fixed;

    public StudioSceneFrame? NextFrame()
    {
        if (fleet.Builder is not { } builder || fleet.Frame is not { } frame || fleet.History is not { } history) { _drawn = null; return null; }
        if (!ReferenceEquals(builder, _builder))
        {
            _builder = builder;
            _drawn = null;
            Select(Kind, Math.Min(Vehicle, builder.Scene.Vehicles.Length - 1));
        }
        if (!ReferenceEquals(frame, _drawn) || Shown != _drawnLayers || Vehicle != _drawnFocus || !ReferenceEquals(builder.Land, _drawnLand))
            (_drawnLand, _picture, _drawn, _drawnLayers, _drawnFocus) = (builder.Land, builder.Build(frame, history, fleet.Index, Shown, Kind is FleetCamera.Fleet or FleetCamera.Top ? -1 : Vehicle, builder.Scene.WaterVisibilityM), frame, Shown, Vehicle);
        Atmosphere = frame.Basin is { } b ? Atmosphere with { VisibilityM = b.VisibilityM, SunElevationDeg = b.SunElevationDeg, SunAzimuthDeg = b.SunAzimuthDeg } : Atmosphere with { VisibilityM = frame.Sea.VisibilityM };
        return new(_picture!.SceneUtf8, frame.T, 0, [], null) { Subject = Kind == FleetCamera.Fleet ? Together(frame) : Of(frame) };
    }

    private CameraSubject Of(FleetFrameV1 frame)
    {
        var v = frame.Vehicles[Math.Clamp(Vehicle, 0, frame.Vehicles.Length - 1)];
        return new(v.Position.X, v.Position.Y, v.Position.Z, v.YawDeg, frame.T);
    }

    /// <summary>The middle of all vehicles, from so far away that everybody is in the picture. The operator's zoom stays a factor of it.</summary>
    private CameraSubject Together(FleetFrameV1 frame)
    {
        double x = (frame.Vehicles.Min(v => v.Position.X) + frame.Vehicles.Max(v => v.Position.X)) / 2, y = (frame.Vehicles.Min(v => v.Position.Y) + frame.Vehicles.Max(v => v.Position.Y)) / 2;
        double spread = frame.Vehicles.Max(v => Math.Sqrt(Math.Pow(v.Position.X - x, 2) + Math.Pow(v.Position.Y - y, 2)));
        if (_fixed) return new(x, y, 0, 0, frame.T);
        if (fleet.IsPreview) (x, y, spread) = (0, 0, fleet.Scene!.AreaHalfM * 0.5); // Before the start the map is the subject.
        if (_distance > 0) _zoom = Math.Clamp(_zoom * Camera.DistanceM / _distance, 0.05, 20);
        double wanted = (25 + spread * 2.1) * _zoom;
        Camera.KeepDistance(_fresh || _distance <= 0 ? wanted : _distance + (wanted - _distance) * 0.04);
        (_distance, _fresh) = (Camera.DistanceM, false);
        return new(x, y, 0, 0, frame.T);
    }
}
