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

public enum ViewportCameraKind : uint { Free = 0, Follow = 1, Orbit = 2, Cinematic = 3, Onboard = 4, Top = 5 }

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
    Default = Route | Trail | Obstacles | Wake | Geofence,
    /// <summary>Layers that an operator switches in the simulation view.</summary>
    Selectable = 0x1FFF | Twin | Uncertainty
}

/// <summary>Visual conditions only. None of these values is seen by the simulation.</summary>
public sealed record ViewportAtmosphere(double WaveAmplitudeM = 0.12, double VisibilityM = 0, double SunAzimuthDeg = 135,
    double SunElevationDeg = 42, double FloorDepthM = 6);

/// <summary>Operator camera state in ENU metres and degrees. Not thread safe; the viewport owns it.</summary>
public sealed class ViewportCamera
{
    public ViewportCameraKind Kind { get; private set; } = ViewportCameraKind.Orbit;
    public bool Orthographic { get; set; }
    public double TargetX { get; private set; }
    public double TargetY { get; private set; }
    public double TargetZ { get; private set; }
    public double YawDeg { get; private set; } = 215;
    public double PitchDeg { get; private set; } = 24;
    public double DistanceM { get; private set; } = 7;
    public double FovDeg { get; private set; } = 50;

    /// <summary>Orbit, follow, onboard and cinematic views stay on the vehicle until the operator pans away.</summary>
    public bool TracksVehicle { get; private set; } = true;

    public void Select(ViewportCameraKind kind, double vehicleLengthM, double missionX = 0, double missionY = 0, double missionRadiusM = 10)
    {
        Kind = kind;
        TracksVehicle = kind is not (ViewportCameraKind.Free or ViewportCameraKind.Top);
        double length = Math.Max(0.5, vehicleLengthM);
        DistanceM = kind == ViewportCameraKind.Top ? Math.Clamp(missionRadiusM * 2.6, 8, 2000) : length * 5;
        PitchDeg = kind == ViewportCameraKind.Follow ? 16 : 24;
        YawDeg = kind is ViewportCameraKind.Follow or ViewportCameraKind.Onboard ? 0 : 215;
        if (kind == ViewportCameraKind.Top) (TargetX, TargetY, TargetZ) = (missionX, missionY, 0);
    }

    /// <summary>Selects an orbit around the vehicle at a chosen distance, for example to inspect a small vehicle.</summary>
    public void Inspect(double distanceM)
    {
        Select(ViewportCameraKind.Orbit, 1);
        DistanceM = Math.Clamp(distanceM, 0.2, 5000);
        FovDeg = 40;
    }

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
            if (Kind == ViewportCameraKind.Follow) YawDeg += vehicleYawDeg + 180;
            (TargetX, TargetY, TargetZ) = (vehicleX, vehicleY, vehicleZ);
            Kind = ViewportCameraKind.Free;
            TracksVehicle = false;
        }
        TargetX += dx;
        TargetY += dy;
    }

    public void LookAt(double x, double y, double z)
    {
        if (TracksVehicle) Kind = ViewportCameraKind.Free;
        TracksVehicle = false;
        (TargetX, TargetY, TargetZ) = (x, y, z);
    }

    public VizNativeView ToNative(ViewportLayers layers, ViewportAtmosphere atmosphere, double timeSeconds) => new()
    {
        StructSize = VizNativeView.NativeSize,
        Camera = (uint)Kind,
        Flags = (Orthographic ? 1u : 0) | (TracksVehicle ? 2u : 0),
        Layers = (uint)layers,
        // The native camera reads the target as an offset while it tracks the vehicle.
        TargetX = TracksVehicle ? 0 : TargetX, TargetY = TracksVehicle ? 0 : TargetY, TargetZ = TracksVehicle ? 0 : TargetZ,
        YawDeg = YawDeg, PitchDeg = PitchDeg, DistanceM = DistanceM, FovDeg = FovDeg,
        TimeS = timeSeconds, WaveAmplitudeM = atmosphere.WaveAmplitudeM, VisibilityM = atmosphere.VisibilityM,
        SunAzimuthDeg = atmosphere.SunAzimuthDeg, SunElevationDeg = atmosphere.SunElevationDeg,
        FloorDepthM = atmosphere.FloorDepthM
    };
}
