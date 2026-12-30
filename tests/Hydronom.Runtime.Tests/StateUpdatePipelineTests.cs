using Hydronom.Core.Fusion.Models;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.State.Authority;
using Hydronom.Core.State.Models;
using Hydronom.Runtime.StateRuntime;
using Xunit;

namespace Hydronom.Runtime.Tests;

public sealed class StateUpdatePipelineTests
{
    private static readonly DateTime Start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static StateUpdateCandidate At(DateTime at, double x, double z)
    {
        var seen = new FusionComponentEvidence(FusionComponentMode.Measured, new FusionObservation("s", "gps0", "gps0", SensorDataKind.Imu, at, null));
        return StateUpdateCandidate.FromOperationalState(VehicleOperationalState.CreateInitial("vtol") with
        {
            TimestampUtc = at, Pose = VehiclePose.Zero with { X = x, Z = z }, SourceKind = VehicleStateSourceKind.CSharpFusion, Confidence = 0.9
        }, "test") with { TemporalEvidence = new FusionTemporalEvidence(FusionInputDomain.Physical, at, at, at, seen, seen, seen, seen, seen, default, default, seen) };
    }

    [Fact]
    public void Impossible_place_is_refused_but_the_height_goes_on()
    {
        var store = new VehicleStateStore("vtol", StateAuthorityMode.CSharpPrimary);
        var pipeline = new StateUpdatePipeline(new(StateAuthorityPolicy.CSharpPrimary), store);
        Assert.True(pipeline.Submit(At(Start, 0, 40), Start).Accepted);
        for (int i = 1; i <= 100; i++)
        {
            var at = Start.AddMilliseconds(100 * i);
            var result = pipeline.Submit(At(at, 300, 40 - 0.02 * i), at);
            Assert.True(result.Accepted, result.Reason);
            Assert.Equal((0.0, 40 - 0.02 * i), (result.StateAfter.Pose.X, result.StateAfter.Pose.Z)); // Never the place, always the height.
            Assert.Equal(FusionComponentMode.Unavailable, result.StateAfter.TemporalEvidence!.Value.HorizontalPosition.Mode); // And nobody takes the old place for a measured one.
        }
        // A height that jumps is refused as before.
        var high = Start.AddMilliseconds(10_100);
        Assert.False(pipeline.Submit(At(high, 0, 200), high).Accepted);
    }
}
