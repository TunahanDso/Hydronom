using Hydronom.Simulation.Fleet;
using Xunit;

namespace Hydronom.FleetSim.Tests;

public class P11Tests
{
    [Fact] public void AcousticAdmission() => P11Checks.Admission();
    [Fact] public void PartitionFence() => P11Checks.Handover();
    [Fact] public void ConflictingEvidence() => P11Checks.Evidence();
    [Fact] public void ExtraAidDoesNotShiftLaterProbe()
    {
        for (int i = 0; i < 1000; i++)
            Assert.Equal(P11Checks.Delivery(i, false), P11Checks.Delivery(i, true));
    }

    [Fact] public void LifelineLanes()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root.Parent is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "Hydronom.FleetSim"))) root = root.Parent;
        P11Checks.Traffic(FleetScenario.Load(Path.Combine(root.FullName, "src", "Hydronom.FleetSim", "Scenarios", "operation_lifeline_v1.json")));
    }
}
