using System.Runtime.InteropServices;

namespace Hydronom.Studio.Client.Visualization;

/// <summary>Binary layout of the native <c>VizViewC</c>. Field order and sizes must match the Rust crate.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct VizNativeView
{
    public uint StructSize, Camera, Flags, Layers;
    public double TargetX, TargetY, TargetZ, YawDeg, PitchDeg, DistanceM, FovDeg, TimeS, WaveAmplitudeM,
        VisibilityM, SunAzimuthDeg, SunElevationDeg, FloorDepthM;

    public static uint NativeSize => (uint)Marshal.SizeOf<VizNativeView>();
}

/// <summary>Values up to <see cref="Top"/> are native cameras. The others are composed here from a native one.</summary>
public enum ViewportCameraKind : uint { Free = 0, Follow = 1, Orbit = 2, Cinematic = 3, Onboard = 4, Top = 5, Chase = 6, Side = 7, Underwater = 8 }

[Flags]
public enum ViewportLayers : uint
{
    None = 0, Grid = 1, Axes = 2, Route = 4, Trail = 8, Sensors = 16, Forces = 32, Velocity = 64, Centers = 128,
    Estimate = 256, Geofence = 512, Obstacles = 1024, Wake = 2048, Collision = 4096,
    /// <summary>Workshop backdrop instead of the mission environment.</summary>
    Neutral = 8192,
    Twin = 16384,
    /// <summary>Hides the vehicle at its simulated true pose.</summary>
    HideTruth = 32768,
    Uncertainty = 65536,
    /// <summary>Requested and achieved force and torque of the whole vehicle.</summary>
    Wrench = 1 << 17,
    Flow = 1 << 18,
    /// <summary>What sensors measured. <see cref="Sensors"/> is the declared volume.</summary>
    Measurements = 1 << 19,
    Forecast = 1 << 20,
    WorldAxes = 1 << 21,
    /// <summary>Clears the water surface so that the seabed and divers show from above.</summary>
    ClearSea = 1 << 22,
    Default = Route | Trail | Obstacles | Wake | Geofence,
    /// <summary>Layers that an operator switches in the simulation view.</summary>
    Selectable = 0x1FFF | Twin | Uncertainty | Wrench | Flow | Measurements | Forecast | WorldAxes
}

/// <summary>Visual conditions only. None of these values is seen by the simulation.</summary>
public sealed record ViewportAtmosphere(double WaveAmplitudeM = 0.12, double VisibilityM = 0, double SunAzimuthDeg = 135,
    double SunElevationDeg = 42, double FloorDepthM = 6);

/// <summary>What a tracking camera looks at, at one display time.</summary>
public readonly record struct CameraSubject(double X, double Y, double Z, double YawDeg, double Seconds);

/// <summary>
/// Operator camera state in ENU metres and degrees. Not thread safe; the viewport owns it.
/// <see cref="Advance"/> smooths the tracked pose and blends between cameras. This only moves the eye: the drawn vehicle keeps its recorded pose.
/// </summary>
public sealed class ViewportCamera
{
    public const double TransitionSeconds = 0.6;
    private const double PositionLag = 0.12, HeightLag = 0.35;

    /// <summary>A camera around a world point.</summary>
    private readonly record struct Rig(double X, double Y, double Z, double YawDeg, double PitchDeg, double DistanceM, double FovDeg);

    private double _length = 1, _cinematicDeg, _blend = 1;
    private CameraSubject? _smooth, _latest;
    private Rig? _rig, _from;

    public ViewportCameraKind Kind { get; private set; } = ViewportCameraKind.Orbit;
    public bool Orthographic { get; set; }
    public double TargetX { get; private set; }
    public double TargetY { get; private set; }
    public double TargetZ { get; private set; }
    public double YawDeg { get; private set; } = 215;
    public double PitchDeg { get; private set; } = 24;
    public double DistanceM { get; private set; } = 7;
    public double FovDeg { get; private set; } = 50;
    public bool InTransition => _blend < 1;

    /// <summary>Views on the vehicle stay there until the operator pans away.</summary>
    public bool TracksVehicle { get; private set; } = true;

    private bool TurnsWithVehicle => Kind is ViewportCameraKind.Follow or ViewportCameraKind.Chase or ViewportCameraKind.Side or ViewportCameraKind.Underwater;
    /// <summary>Direction from the vehicle to the eye, relative to its heading, before the operator turns the view.</summary>
    private double Bearing => Kind == ViewportCameraKind.Side ? -90 : 180;

    public void Select(ViewportCameraKind kind, double vehicleLengthM, double missionX = 0, double missionY = 0, double missionRadiusM = 10)
    {
        BeginTransition();
        Kind = kind;
        TracksVehicle = kind is not (ViewportCameraKind.Free or ViewportCameraKind.Top);
        _length = Math.Max(0.5, vehicleLengthM);
        _cinematicDeg = 0;
        (YawDeg, PitchDeg, DistanceM, FovDeg) = kind switch
        {
            ViewportCameraKind.Follow => (0, 16, _length * 5, 50),
            ViewportCameraKind.Chase => (0, 9, _length * 3.4, 62),
            ViewportCameraKind.Side => (0, 6, _length * 4, 45),
            ViewportCameraKind.Underwater => (35, -20, _length * 3.5, 60),
            ViewportCameraKind.Cinematic => (215, 14, _length * 4.5, 40),
            ViewportCameraKind.Onboard => (0, 10, _length * 5, 65),
            ViewportCameraKind.Top => (270, 24, Math.Clamp(missionRadiusM * 2.6, 8, 2000), 50),
            _ => (215.0, 24.0, _length * 5, 50.0)
        };
        if (kind == ViewportCameraKind.Top) (TargetX, TargetY, TargetZ) = (missionX, missionY, 0);
        else if (kind == ViewportCameraKind.Free && _latest is { } v) (TargetX, TargetY, TargetZ) = (v.X, v.Y, v.Z);
    }

    /// <summary>Selects an orbit around the vehicle at a chosen distance, for example to inspect a small vehicle.</summary>
    public void Inspect(double distanceM)
    {
        Select(ViewportCameraKind.Orbit, 1);
        DistanceM = Math.Clamp(distanceM, 0.2, 5000);
        FovDeg = 40;
    }

    /// <summary>Changes the distance without a jump of the direction, for a view that keeps several things in the picture.</summary>
    public void KeepDistance(double distanceM) => DistanceM = Math.Clamp(distanceM, 0.2, 5000);

    /// <summary>Direction from the target to the eye, as compass-free azimuth (0 is east) and height above the horizon.</summary>
    public void Aim(double yawDeg, double pitchDeg) => (YawDeg, PitchDeg) = (yawDeg % 360, Math.Clamp(pitchDeg, -85, 89));

    public void Orbit(double yawDeg, double pitchDeg)
    {
        if (Kind == ViewportCameraKind.Top) return;
        YawDeg = (YawDeg + yawDeg) % 360;
        PitchDeg = Math.Clamp(PitchDeg + pitchDeg, -85, 89);
    }

    public void Zoom(double notches)
    {
        if (Kind == ViewportCameraKind.Onboard) FovDeg = Math.Clamp(FovDeg * Math.Pow(1.1, -notches), 15, 100);
        else DistanceM = Math.Clamp(DistanceM * Math.Pow(1.15, -notches), 0.2, 5000);
    }

    /// <summary>
    /// Moves the target by a world displacement. Leaving a tracked view keeps the current eye direction and
    /// continues as a free camera around the vehicle's present position.
    /// </summary>
    public void Pan(double dx, double dy, double vehicleX, double vehicleY, double vehicleZ, double vehicleYawDeg)
    {
        if (Kind == ViewportCameraKind.Onboard) return;
        if (TracksVehicle)
        {
            YawDeg = EyeYaw(_smooth?.YawDeg ?? vehicleYawDeg);
            (TargetX, TargetY, TargetZ) = _smooth is { } s ? (s.X, s.Y, s.Z) : (vehicleX, vehicleY, vehicleZ);
            Kind = ViewportCameraKind.Free;
            TracksVehicle = false;
            _blend = 1;
        }
        TargetX += dx;
        TargetY += dy;
    }

    public void LookAt(double x, double y, double z)
    {
        BeginTransition();
        if (TracksVehicle) Kind = ViewportCameraKind.Free;
        TracksVehicle = false;
        (TargetX, TargetY, TargetZ) = (x, y, z);
    }

    private double EyeYaw(double heading) => Kind switch
    {
        ViewportCameraKind.Cinematic => YawDeg + _cinematicDeg,
        _ when TurnsWithVehicle => heading + Bearing + YawDeg,
        _ => YawDeg
    };

    private void BeginTransition()
    {
        if (_rig is not { } now) return;
        _from = now;
        _blend = 0;
    }

    /// <summary>Moves the camera on by one drawn frame. A jump of the subject, such as a seek, is taken over at once.</summary>
    public void Advance(double wallSeconds, CameraSubject? subject)
    {
        wallSeconds = Math.Clamp(wallSeconds, 0, 0.25);
        _latest = subject;
        if (subject is not { } now) { _smooth = null; _rig = null; _blend = 1; return; }
        // The lag is measured in simulated time as well, so that a fast replay does not leave the vehicle behind.
        double simulated = _smooth is { } last ? now.Seconds - last.Seconds : 0, dt = Math.Max(wallSeconds, simulated);
        _smooth = _smooth is not { } s || simulated is < 0 or > 1.5 || Math.Abs(now.X - s.X) + Math.Abs(now.Y - s.Y) + Math.Abs(now.Z - s.Z) > 10 + _length * 4
            ? now
            : new(Near(s.X, now.X, PositionLag), Near(s.Y, now.Y, PositionLag), Near(s.Z, now.Z, HeightLag),
                s.YawDeg + Math.IEEERemainder(now.YawDeg - s.YawDeg, 360) * Share(Kind == ViewportCameraKind.Chase ? 0.7 : 0.4), now.Seconds);
        double Share(double lag) => 1 - Math.Exp(-dt / lag);
        double Near(double from, double to, double lag) => from + (to - from) * Share(lag);

        if (Kind == ViewportCameraKind.Cinematic) _cinematicDeg = (_cinematicDeg + 7 * wallSeconds) % 360;
        var goal = Goal(_smooth.Value);
        _blend = Math.Min(1, _blend + wallSeconds / TransitionSeconds);
        double k = _blend * _blend * _blend * (_blend * (_blend * 6 - 15) + 10);
        _rig = _blend >= 1 || _from is not { } f ? goal : new(f.X + (goal.X - f.X) * k, f.Y + (goal.Y - f.Y) * k, f.Z + (goal.Z - f.Z) * k,
            f.YawDeg + Math.IEEERemainder(goal.YawDeg - f.YawDeg, 360) * k, f.PitchDeg + (goal.PitchDeg - f.PitchDeg) * k,
            f.DistanceM * Math.Pow(goal.DistanceM / f.DistanceM, k), f.FovDeg + (goal.FovDeg - f.FovDeg) * k);
    }

    private Rig Goal(CameraSubject s)
    {
        if (!TracksVehicle) return new(TargetX, TargetY, TargetZ, Kind == ViewportCameraKind.Top ? 270 : YawDeg, Kind == ViewportCameraKind.Top ? 89 : PitchDeg, DistanceM, FovDeg);
        double lift = 0.12 * _length, ahead = Kind switch { ViewportCameraKind.Chase => 0.7 * _length, ViewportCameraKind.Onboard => 2 * _length, _ => 0 };
        var (sin, cos) = Math.SinCos(s.YawDeg * Math.PI / 180);
        double x = s.X + cos * ahead, y = s.Y + sin * ahead;
        if (Kind == ViewportCameraKind.Onboard) return new(x, y, s.Z + 2 * lift, s.YawDeg + 180, 4, 2.4 * _length, FovDeg); // Leads to the native cockpit view.
        return new(x, y, s.Z + lift, EyeYaw(s.YawDeg), PitchDeg, DistanceM, FovDeg);
    }

    /// <summary>Stands at its place at once, as after a cut in a film.</summary>
    public void Cut() => (_smooth, _latest, _rig, _from, _blend) = (null, null, null, null, 1);

    /// <summary>A copy that starts without a history of the tracked pose.</summary>
    public ViewportCamera Detach()
    {
        var copy = (ViewportCamera)MemberwiseClone();
        (copy._smooth, copy._latest, copy._rig, copy._from, copy._blend) = (null, null, null, null, 1);
        return copy;
    }

    public VizNativeView ToNative(ViewportLayers layers, ViewportAtmosphere atmosphere, double timeSeconds)
    {
        var view = new VizNativeView
        {
            StructSize = VizNativeView.NativeSize, Layers = (uint)layers,
            TimeS = timeSeconds, WaveAmplitudeM = atmosphere.WaveAmplitudeM, VisibilityM = atmosphere.VisibilityM,
            SunAzimuthDeg = atmosphere.SunAzimuthDeg, SunElevationDeg = atmosphere.SunElevationDeg, FloorDepthM = atmosphere.FloorDepthM
        };
        uint flat = Orthographic ? 1u : 0;
        // The cockpit rolls and pitches with the vehicle, and the top view points north; both are native cameras.
        bool native = _rig is null || !InTransition && Kind is (ViewportCameraKind.Onboard or ViewportCameraKind.Top);
        if (!native && _rig is { } r)
        {
            (view.Camera, view.Flags) = ((uint)ViewportCameraKind.Free, flat);
            (view.TargetX, view.TargetY, view.TargetZ) = (r.X, r.Y, r.Z);
            (view.YawDeg, view.PitchDeg, view.DistanceM, view.FovDeg) = (r.YawDeg, r.PitchDeg, r.DistanceM, r.FovDeg);
            return view;
        }
        view.Camera = (uint)(Kind <= ViewportCameraKind.Top ? Kind : ViewportCameraKind.Follow);
        view.Flags = flat | (TracksVehicle ? 2u : 0);
        // The native camera reads the target as an offset while it tracks the vehicle.
        if (!TracksVehicle) (view.TargetX, view.TargetY, view.TargetZ) = (TargetX, TargetY, TargetZ);
        (view.YawDeg, view.PitchDeg, view.DistanceM, view.FovDeg) = (Kind == ViewportCameraKind.Side ? YawDeg + 90 : YawDeg, PitchDeg, DistanceM, FovDeg);
        return view;
    }
}
