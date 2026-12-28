using Hydronom.ResilienceLab.Domain;
using Hydronom.ResilienceLab.Execution;
using Xunit;

namespace Hydronom.ResilienceLab.Tests;

public sealed class CapabilityAndClassificationTests
{
    [Theory]
    [InlineData("Mavera", "hydronom_usv_mavera_2026", "sensor_gps", "intermittent_loss")]
    [InlineData("Mavera", "hydronom_usv_mavera_2026", "sensor_imu", "frozen_reading")]
    [InlineData("Mavera", "hydronom_usv_mavera_2026", "sensor_lidar", "partial_scan")]
    [InlineData("Derun", "hydronom_uuv_main_2026", "environment", "buoyancy_variation")]
    [InlineData("ARAZI", "hydronom_ugv_arazi_ref", "environment", "reduced_lateral_grip")]
    [InlineData("Yelkin", "hydronom_sailboat_yelkin_2026", "environment", "wind_direction_change")]
    [InlineData("Mavera", "hydronom_usv_mavera_2026", "environment", "reduced_wind")]
    public async Task UnsupportedProductionFaults_AlwaysClassifyAsUNSUPPORTED_NeverPASS(
        string family, string profile, string domain, string faultType)
    {
        var paths = RepoLocator.Resolve();
        var runner = new BaselineAndFaultRunner(paths);
        var sc = new ScenarioDefinition
        {
            ScenarioId = $"unsupported_{domain}_{faultType}",
            VehicleFamily = family,
            VehicleProfile = profile,
            ExecutionMode = "sil_session",
            Mission = new MissionSpec { Waypoints = new[] { new WaypointPoint(8, 0, 0) } },
            Faults = new[]
            {
                new FaultSpec
                {
                    FaultId = "f_unsup",
                    Domain = domain,
                    FaultType = faultType,
                    Start = new FaultStartSpec { TriggerKind = FaultTriggerKind.TickIndex, TickIndex = 5 }
                }
            }
        };

        var result = await runner.ExecuteScenarioAsync(sc);
        Assert.Equal(TestClassification.UNSUPPORTED, result.Classification);
        Assert.Equal(MissionOutcomeKind.NotExecuted, result.MissionOutcome);
        Assert.Equal(FaultHandlingOutcomeKind.Unsupported, result.FaultHandlingOutcome);
        Assert.False(string.IsNullOrWhiteSpace(result.MissingContractGap));
    }

    [Fact]
    public async Task InvalidConfiguration_ClassifiesAsINVALID_CONFIGURATION_NeverPASS()
    {
        var paths = RepoLocator.Resolve();
        var runner = new BaselineAndFaultRunner(paths);
        var invalid = new ScenarioDefinition
        {
            ScenarioId = "",
            VehicleFamily = "Mavera",
            VehicleProfile = "hydronom_usv_mavera_2026",
            Mission = new MissionSpec { Waypoints = Array.Empty<WaypointPoint>() }
        };

        var result = await runner.ExecuteScenarioAsync(invalid);
        Assert.Equal(TestClassification.INVALID_CONFIGURATION, result.Classification);
        Assert.Equal(MissionOutcomeKind.NotExecuted, result.MissionOutcome);
    }

    [Fact]
    public void ThreeStageFaultProof_RequiresAllThreeStages()
    {
        var partial1 = new FaultInjectionProof("f1", "sensor_gps", "static_loss", true, "req", false, "not applied", false, "none");
        var partial2 = new FaultInjectionProof("f1", "sensor_gps", "static_loss", true, "req", true, "applied", false, "ignored");
        var complete = new FaultInjectionProof("f1", "sensor_gps", "static_loss", true, "req", true, "applied", true, "observed");

        Assert.False(partial1.AllThreeStagesProven);
        Assert.False(partial2.AllThreeStagesProven);
        Assert.True(complete.AllThreeStagesProven);
    }
}
