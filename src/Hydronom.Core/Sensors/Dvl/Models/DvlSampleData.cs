namespace Hydronom.Core.Sensors.Dvl.Models;

/// <summary>Bottom-track velocity of a Doppler velocity log in the body frame (X forward, Y left, Z up).</summary>
/// <param name="AltitudeM">Height over the bottom. Null when the instrument did not report it.</param>
/// <param name="BottomLock">False when the bottom is out of range. The velocity is then no measurement.</param>
public readonly record struct DvlSampleData(double ForwardMps, double LeftMps, double UpMps, double? AltitudeM, bool BottomLock)
{
    public bool IsFinite => double.IsFinite(ForwardMps) && double.IsFinite(LeftMps) && double.IsFinite(UpMps) && double.IsFinite(AltitudeM ?? 0);
}
