using System.Text.Json;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Simulation;
using Xunit;

namespace Hydronom.Studio.Tests;

public sealed class SessionTraceTests
{
    private const string Head = """
        "tick":7,"simTimeSec":0.4,"runtimePid":11,"hydRustPid":12,"profileId":"p","vehicleId":"v","controlMode":"AUTO","posX":1,"posY":2,"posZ":0,"yawDeg":3,
        "velX":0.5,"velY":0,"velZ":0,"achievedFx":4,"achievedFy":0,"achievedFz":0,"achievedTx":0,"achievedTy":0,"achievedTz":0
        """;
    private static SilObservationV1 Read(string fields) =>
        new SilSessionTrace(new SilMissionV2(2, "p", 60, -10, 10, [new(SilLegKindV2.Waypoint, 5, 0, 0)])).Read("{" + Head.ReplaceLineEndings("") + fields + "}")!;

    [Fact]
    public void RecordOfAnOlderRuntime_NamesWhatItDoesNotHave()
    {
        var detail = Read("").Detail!;
        Assert.Contains("Thrusters", detail.Unreported!);
        Assert.True(detail is { Plan: null, Arrival: null, Forecasts: null, Sensors: null, SaturationRatio: null, Integrated.HydRustPid: 12 });
    }

    [Fact]
    public void Detail_ArrivesUnchanged_WithTheProcessEvidence()
    {
        var sent = new SilDetailV1(new(0.5, 0, 0), null, new(4, 0, 0), new(0, 0, 0), null, new("Active", "r", 0, 1, 4, false), [new("t0", 0.5, 2, true)], null, "Navigate", "PLAN", 0, 1)
        {
            Plan = new(false, "NoRoute", 3, [], null, 1.25, "wall", 0.4, true, 50, 1, 2), Clearance = new(0.2, 1.5, false, true),
            Arrival = new("Arrive", 1.1, 0.75, null, null, null, 0.3, 0.5, false), Forecasts = [new(0.35, 4.35, new(3, 2, 0), 5, null, null, "Active", "v1", null)]
        };
        var seen = Read(",\"rollDeg\":1.5,\"pitchDeg\":-2,\"detail\":" + JsonSerializer.Serialize(sent));
        Assert.Equal((1.5, -2.0), (seen.RollDeg, seen.PitchDeg));
        Assert.Equal(12, seen.Detail!.Integrated!.HydRustPid);
        Assert.Equal(JsonSerializer.Serialize(sent), JsonSerializer.Serialize(seen.Detail with { Integrated = null }));
    }
}
