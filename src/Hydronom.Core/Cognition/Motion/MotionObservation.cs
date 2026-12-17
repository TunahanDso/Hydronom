using Hydronom.Core.Cognition.Models;
using Hydronom.Core.Domain;

namespace Hydronom.Core.Cognition.Motion;

/// <summary>World-frame SI position and velocity. No control command or mutating service is exposed.</summary>
public readonly record struct MotionObservation(CognitiveContextStamp Context, Vec3 PositionMeters, Vec3 VelocityMps)
{
    public bool IsValid => Context.IsValid && IsFinite(PositionMeters) && IsFinite(VelocityMps);
    public static bool IsFinite(Vec3 value) =>
        double.IsFinite(value.X) && double.IsFinite(value.Y) && double.IsFinite(value.Z);
}
