using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Hydronom.Contracts;
using Xunit;
using Xunit.Abstractions;

namespace Hydronom.Autonomy.AcceptanceTests;

/// <summary>
/// Real multi-process (<c>Hydronom.Runtime.dll --sil-session</c> + separate <c>hydrust-host</c> OS process)
/// verification of P0 scheduled sensor fault injection:
/// 1. Mid-mission GPS dropout + recovery (Profile sensor source)
/// 2. Mid-mission GPS latency (original CaptureUtc timestamp preserved + true age) + recovery
/// 3. Mid-mission frozen IMU (ImuStuck) + recovery
/// 4. Mid-mission depth offset (DepthOffset) on Derun UUV + recovery
/// 5. Fault-free baseline run is bit-for-bit unchanged
/// 6. Identical seed produces bit-for-bit identical fault audit events and trajectories across runs
/// 7. Non-Sim execution mode with configured sensor faults is rejected fail-closed at startup
/// </summary>
[Collection("RuntimeAutonomyHost")]
public sealed class ScheduledSensorFaultRealProcessTests
{
    private readonly ITestOutputHelper _output;

    public ScheduledSensorFaultRealProcessTests(ITestOutputHelper output) => _output = output;

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate Hydronom.sln.");
    }

    private sealed record RealFaultProcessOutcome(
        int ExitCode,
        string Stdout,
        string Stderr,
        IReadOnlyList<JsonElement> Ticks,
        SensorFaultTelemetrySnapshotV1? Audit);

    private static async Task<RealFaultProcessOutcome> RunRealProcessSilWithFaultsAsync(
        string profileId,
        string vehicleId,
        string sensorSource,
        object[]? sensorFaults,
        int seed = 4101,
        int ticks = 60,
        string simMode = "Sim",
        bool enableDepth = false)
    {
        string repoRoot = FindRepoRoot();
        string hydRustExe = HydRustHostBinaryResolver.ResolveOrBuild(repoRoot);
        string runtimeBin = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "bin", "Release", "net8.0");
        string runtimeDll = Path.Combine(runtimeBin, "Hydronom.Runtime.dll");
        string profilesRoot = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles");

        string auditPath = Path.Combine(Path.GetTempPath(), $"hyd_fault_audit_{Guid.NewGuid():N}.json");
        string cfgPath = Path.Combine(Path.GetTempPath(), $"hyd_fault_cfg_{Guid.NewGuid():N}.json");

        var silSection = new Dictionary<string, object?>
        {
            ["LongMission"] = false,
            ["Ticks"] = ticks,
            ["TaskName"] = "HeadingHold",
            ["TargetX"] = "15.0",
            ["TargetY"] = "5.0",
            ["TargetZ"] = enableDepth ? "-1.2" : "0.0",
            ["Arm"] = true,
            ["EmitPerTick"] = true,
            ["SensorFaultAuditPath"] = auditPath
        };
        if (sensorFaults is not null)
            silSection["SensorFaults"] = sensorFaults;

        var cfg = new Dictionary<string, object?>
        {
            ["Simulation"] = new { Mode = simMode, AllowExternalPoseOverride = false },
            ["SensorSource"] = new { Type = "None" },
            ["VehicleProfile"] = new
            {
                Enabled = true,
                ProfilesRoot = profilesRoot,
                ProfileId = profileId,
                VehicleId = vehicleId,
                SensorSource = sensorSource
            },
            ["Execution"] = new
            {
                HydRustHost = new
                {
                    Enabled = true,
                    ExecutablePath = hydRustExe,
                    ExecutorId = "hydrust-p04",
                    LocalVirtualArm = true,
                    StepBudgetUs = 4000,
                    ReadTimeoutMs = 3000,
                    SessionId = 8400 + Math.Abs(seed % 500),
                    SessionEpoch = 1
                }
            },
            ["ActiveDigitalTwin"] = new { Mode = "Shadow", SilEnergyWh = 120.0, MinReserveEnergyWh = 10.0 },
            ["SilSession"] = silSection,
            ["ScenarioRuntime"] = new { Enabled = false },
            ["MotorController"] = new { Type = "Mock" },
            ["AI"] = new { Provider = "disabled" },
            ["Runtime"] = new
            {
                TickMs = 50,
                DecisionStateMode = "EstimatedOnly",
                EnforceMissionObservability = true,
                UseSyntheticStateWhenNoExternal = true,
                Cognition = new { Enabled = false },
                TelemetrySummary = new
                {
                    Enabled = true,
                    VehicleId = vehicleId,
                    Every = 1,
                    RandomSeed = seed,
                    EnableDefaultSimSensors = true,
                    EnableImu = true,
                    EnableGps = !enableDepth,
                    EnableDepth = enableDepth,
                    EnableLidar = false,
                    EnableCamera = false
                }
            }
        };

        await File.WriteAllTextAsync(cfgPath, JsonSerializer.Serialize(cfg));
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "dotnet",
                WorkingDirectory = runtimeBin,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(runtimeDll);
            psi.ArgumentList.Add("--sil-session");
            psi.ArgumentList.Add(cfgPath);

            using var proc = Process.Start(psi)!;
            var outTask = proc.StandardOutput.ReadToEndAsync();
            var errTask = proc.StandardError.ReadToEndAsync();
            bool exited = await Task.Run(() => proc.WaitForExit(60_000));
            if (!exited)
            {
                proc.Kill(entireProcessTree: true);
                Assert.Fail($"Real --sil-session timed out for {profileId}");
            }

            string stdout = await outTask;
            string stderr = await errTask;

            var tickList = new List<JsonElement>();
            foreach (string line in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!line.StartsWith('{')) continue;
                using var doc = JsonDocument.Parse(line);
                tickList.Add(doc.RootElement.Clone());
            }

            SensorFaultTelemetrySnapshotV1? audit = null;
            if (File.Exists(auditPath))
            {
                string auditJson = await File.ReadAllTextAsync(auditPath);
                audit = JsonSerializer.Deserialize<SensorFaultTelemetrySnapshotV1>(
                    auditJson,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            }

            return new RealFaultProcessOutcome(proc.ExitCode, stdout, stderr, tickList, audit);
        }
        finally
        {
            try { File.Delete(cfgPath); } catch { }
            try { File.Delete(auditPath); } catch { }
        }
    }

    [Fact]
    public async Task RealProcess_FourCoreFaults_GpsDropout_GpsLatency_ImuStuck_DepthOffset_ExecuteAndRecover()
    {
        // 1. GPS Dropout (Profile sensor source on Mavera USV)
        var gpsDrop = await RunRealProcessSilWithFaultsAsync(
            "hydronom_usv_mavera_2026", "mavera-usv-2026", sensorSource: "Profile",
            sensorFaults: new object[]
            {
                new { FaultId = "mavera_gps_drop", TargetSensor = "gps0", FaultType = "GpsDropout", StartSimTimeSec = "0.60", EndSimTimeSec = "1.40" }
            });
        Assert.True(gpsDrop.ExitCode == 0, $"GPS dropout failed: {gpsDrop.Stderr}");
        Assert.NotNull(gpsDrop.Audit);
        var dropRule = Assert.Single(gpsDrop.Audit!.Rules);
        Assert.True(dropRule.PreFaultNormalReadCount > 0);
        Assert.True(dropRule.RequestedReadCount > 0);
        Assert.Equal(dropRule.RequestedReadCount, dropRule.AppliedReadCount);
        Assert.True(dropRule.RecoveredToNormal);
        Assert.Equal("vehicle-profile", gpsDrop.Audit.SensorSource);

        // 2. GPS Latency (Config sensor source on Mavera USV — preserves original CaptureUtc!)
        var gpsLat = await RunRealProcessSilWithFaultsAsync(
            "hydronom_usv_mavera_2026", "mavera-usv-2026", sensorSource: "Config",
            sensorFaults: new object[]
            {
                new { FaultId = "mavera_gps_lat", TargetSensor = "gps", FaultType = "GpsLatency", StartSimTimeSec = "0.50", EndSimTimeSec = "1.80", LatencySec = "0.30" }
            });
        Assert.True(gpsLat.ExitCode == 0, $"GPS latency failed: {gpsLat.Stderr}");
        Assert.NotNull(gpsLat.Audit);
        var latRule = Assert.Single(gpsLat.Audit!.Rules);
        Assert.True(latRule.RecoveredToNormal);
        var releasedDelayed = gpsLat.Audit.Events.Where(e => e.Applied && e.SampleDelivered && e.EffectiveAgeMs >= 299.0).ToList();
        Assert.NotEmpty(releasedDelayed);
        Assert.All(releasedDelayed, ev => Assert.True(ev.OriginalCaptureUtc < ev.DeliveryUtc));

        // 3. Frozen IMU (Profile sensor source on Mavera USV)
        var imuStuck = await RunRealProcessSilWithFaultsAsync(
            "hydronom_usv_mavera_2026", "mavera-usv-2026", sensorSource: "Profile",
            sensorFaults: new object[]
            {
                new { FaultId = "mavera_imu_stuck", TargetSensor = "imu0", FaultType = "ImuStuck", StartSimTimeSec = "0.60", EndSimTimeSec = "1.40" }
            });
        Assert.True(imuStuck.ExitCode == 0, $"IMU stuck failed: {imuStuck.Stderr}");
        Assert.NotNull(imuStuck.Audit);
        Assert.True(imuStuck.Audit!.Rules[0].AppliedReadCount > 0);
        Assert.True(imuStuck.Audit.Rules[0].RecoveredToNormal);

        // 4. Depth Offset (Profile sensor source on Derun UUV)
        var depthOff = await RunRealProcessSilWithFaultsAsync(
            "hydronom_uuv_main_2026", "hydronom-uuv-main", sensorSource: "Profile",
            sensorFaults: new object[]
            {
                new { FaultId = "derun_depth_off", TargetSensor = "depth0", FaultType = "DepthOffset", StartSimTimeSec = "0.50", EndSimTimeSec = "1.30", OffsetMeters = "0.85" }
            },
            enableDepth: true);
        Assert.True(depthOff.ExitCode == 0, $"Depth offset failed: {depthOff.Stderr}");
        Assert.NotNull(depthOff.Audit);
        Assert.True(depthOff.Audit!.Rules[0].AppliedReadCount > 0);
        Assert.True(depthOff.Audit.Rules[0].RecoveredToNormal);

        _output.WriteLine(
            $"[P0 4-Fault Real-Process PASS] GpsDrop(applied={dropRule.AppliedReadCount}) " +
            $"GpsLat(releasedDelayed={releasedDelayed.Count},ageMs={releasedDelayed[0].EffectiveAgeMs:F1}) " +
            $"ImuStuck(applied={imuStuck.Audit.Rules[0].AppliedReadCount}) " +
            $"DepthOff(applied={depthOff.Audit.Rules[0].AppliedReadCount})");
    }

    [Fact]
    public async Task RealProcess_FaultFreeRunUnchanged_AndSameSeedProducesIdenticalFaultEvents()
    {
        // A. Fault-free baseline vs empty SensorFaults array -> bit-for-bit identical trajectories!
        var noKey = await RunRealProcessSilWithFaultsAsync(
            "hydronom_usv_mavera_2026", "mavera-usv-2026", "Profile", sensorFaults: null, seed: 5151, ticks: 40);
        var emptyArray = await RunRealProcessSilWithFaultsAsync(
            "hydronom_usv_mavera_2026", "mavera-usv-2026", "Profile", sensorFaults: Array.Empty<object>(), seed: 5151, ticks: 40);

        Assert.Equal(0, noKey.ExitCode);
        Assert.Equal(0, emptyArray.ExitCode);
        Assert.Null(noKey.Audit);
        Assert.Null(emptyArray.Audit);
        Assert.Equal(noKey.Ticks.Count, emptyArray.Ticks.Count);
        for (int i = 0; i < noKey.Ticks.Count; i++)
        {
            Assert.Equal(noKey.Ticks[i].GetProperty("posX").GetDouble(), emptyArray.Ticks[i].GetProperty("posX").GetDouble(), 12);
            Assert.Equal(noKey.Ticks[i].GetProperty("posY").GetDouble(), emptyArray.Ticks[i].GetProperty("posY").GetDouble(), 12);
            Assert.Equal(noKey.Ticks[i].GetProperty("yawDeg").GetDouble(), emptyArray.Ticks[i].GetProperty("yawDeg").GetDouble(), 12);
            Assert.Equal(noKey.Ticks[i].GetProperty("energyStepWh").GetDouble(), emptyArray.Ticks[i].GetProperty("energyStepWh").GetDouble(), 12);
        }

        // B. Two independent OS runs with identical seed + stochastic IMU bias drift -> identical fault audit & trajectory!
        var faults = new object[]
        {
            new { FaultId = "det_drift", TargetSensor = "imu0", FaultType = "ImuBiasDrift", StartSimTimeSec = "0.40", EndSimTimeSec = "1.20", BiasZ = "0.25", RandomWalkZ = "0.10" },
            new { FaultId = "det_drop", TargetSensor = "gps0", FaultType = "GpsDropout", StartSimTimeSec = "0.60", EndSimTimeSec = "1.00" }
        };
        var run1 = await RunRealProcessSilWithFaultsAsync("hydronom_usv_mavera_2026", "mavera-usv-2026", "Profile", faults, seed: 7777, ticks: 50);
        var run2 = await RunRealProcessSilWithFaultsAsync("hydronom_usv_mavera_2026", "mavera-usv-2026", "Profile", faults, seed: 7777, ticks: 50);

        Assert.Equal(0, run1.ExitCode);
        Assert.Equal(0, run2.ExitCode);
        Assert.NotNull(run1.Audit);
        Assert.NotNull(run2.Audit);
        Assert.Equal(JsonSerializer.Serialize(run1.Audit), JsonSerializer.Serialize(run2.Audit));
        for (int i = 0; i < run1.Ticks.Count; i++)
        {
            Assert.Equal(run1.Ticks[i].GetProperty("posX").GetDouble(), run2.Ticks[i].GetProperty("posX").GetDouble(), 12);
            Assert.Equal(run1.Ticks[i].GetProperty("yawDeg").GetDouble(), run2.Ticks[i].GetProperty("yawDeg").GetDouble(), 12);
        }

        // C. Non-Sim execution mode with faults -> fail-closed rejection at startup!
        var rejected = await RunRealProcessSilWithFaultsAsync(
            "hydronom_usv_mavera_2026", "mavera-usv-2026", "Profile", faults, seed: 7777, ticks: 10, simMode: "Real");
        Assert.NotEqual(0, rejected.ExitCode);
        Assert.Empty(rejected.Ticks);
    }
}
