using System;
using Hydronom.Contracts;
using Xunit;

namespace Hydronom.Core.Tests;

public sealed class P13PerceptionContractsTests
{
    [Fact]
    public void PerceptionContractsV1_ValidatePointCloudAndObservationGuardrails()
    {
        var now = DateTimeOffset.UtcNow;
        var obs = new PerceptionObservationV1(
            PerceptionObservationV1.CurrentSchemaVersion,
            "obs-001", "demirag-01", "cam_thermal", "ThermalCamera",
            now, now.AddMilliseconds(35), "map",
            180.2, 20.1, 0.5, null, null, null,
            1.4, null, 0.82, SarTargetClassV1.Human,
            HardwareTelemetryProvenanceV1.Simulation,
            PerceptionDetectionLevelV1.GeometryBasedDetection,
            PerceptionModelFidelityV1.GeometricStatisticalApproximation,
            true, now.AddSeconds(15));
        Assert.True(obs.HasValidContract());

        var pc = new PointCloudFrameV1(
            PointCloudFrameV1.CurrentSchemaVersion, "arazi-01", "lidar_3d", "lidar_link",
            now, 0, 0, 1.0, PerceptionModelFidelityV1.PhysicalGeometricModel,
            HardwareTelemetryProvenanceV1.Simulation,
            new[] { new PointCloudPointV1(12.5f, 0.2f, 0.1f, 0.7f, 1) });
        Assert.True(pc.IsValid());
    }
}
