namespace Hydronom.Contracts;

// Local pipe protocol. No socket addresses, controller overrides or physical output fields.
public sealed record SilRouteV1(int Version, string ProfileId, double RadiusM, Vector3SiV1[] Points)
{
    public bool IsValid() => Version == 1 && !string.IsNullOrWhiteSpace(ProfileId) &&
        double.IsFinite(RadiusM) && RadiusM > 0 && Points is { Length: > 0 and <= 256 } &&
        Points.All(p => p != null && p.IsFinite() && p.Z == 0 && Math.Sqrt(p.X*p.X + p.Y*p.Y) <= RadiusM);
}

public sealed record SilObservationV1(int Version, string ProfileId, string VehicleId, long Sequence,
    double Seconds, Vector3SiV1 Position, double RollDeg, double PitchDeg, double YawDeg, string ControlMode);
