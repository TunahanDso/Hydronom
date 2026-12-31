using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.Modules.Control;
using Xunit;

namespace Hydronom.Core.Tests;

/// <summary>
/// The controller must reach the speed that the plan asks for. It used to add the drag of one fixed hull instead of the drag of the vehicle, so a boat
/// that was told to go 0.75 m/s went 0.53 m/s and long ways around an obstacle ended in a timeout.
/// </summary>
public sealed class SpeedControlTests
{
    [Theory]
    [InlineData(16.5, 6.2, 11.8, 0.4)]
    [InlineData(16.5, 6.2, 11.8, 0.75)]
    [InlineData(16.5, 6.2, 11.8, 1.05)]
    [InlineData(12.0, 5.0, 10.0, 0.75)]
    [InlineData(12.0, 5.0, 10.0, 1.1)]
    [InlineData(40.0, 2.0, 3.0, 1.0)]
    public void AskedSpeed_IsReached(double massKg, double linearDrag, double quadraticDrag, double askedMps)
    {
        var control = new PlatformControlModule();
        control.SetDynamicsModel(ControlDynamicsAdaptation.Disabled with
            { SurgeMassKg = massKg, SurgeDragLinear = linearDrag, SurgeDragQuadratic = quadraticDrag });
        control.SetCapabilityProfile(VehicleCapabilityProfile.Unknown with { PositiveSurgeAuthority = 40, CanGenerateYawMoment = true });
        var intent = new ControlIntent(ControlIntentKind.Navigate, new Vec3(1000, 0, 0), 0, askedMps, 0, 0, true, false, false, 0, "test");
        double x = 0, v = 0, fastest = 0;
        const double dt = 0.02;
        for (int i = 0; i < 3000; i++)
        {
            var state = VehicleState.Zero with { Position = new Vec3(x, 0, 0), LinearVelocity = new Vec3(v, 0, 0) };
            double force = control.Update(intent, state, dt).Command.Fx;
            v += (force - linearDrag * v - quadraticDrag * v * v) / massKg * dt;
            x += v * dt;
            fastest = System.Math.Max(fastest, v);
        }
        Assert.InRange(v, askedMps * 0.97, askedMps * 1.03);
        Assert.InRange(fastest, 0, askedMps * 1.05);
    }
}
