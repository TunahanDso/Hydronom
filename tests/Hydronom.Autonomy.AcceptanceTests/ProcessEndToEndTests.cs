using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Hydronom.Contracts;
using Xunit;

namespace Hydronom.Autonomy.AcceptanceTests;

/// <summary>
/// HYD-F04-05 — Process-Level Live Mission E2E Test (Reference SIL Scope).
/// Launches real separate OS processes for <c>Hydronom.Runtime.dll</c> and <c>HydronomOps.Gateway.dll</c>
/// on ephemeral loopback ports, drives ARM -> GoToPoint -> Gateway telemetry progress -> arrival -> STOP ->
/// graceful shutdown (exit code 0, zero process leaks).
///
/// Scope note: Passing this Reference SIL process test does NOT grant Estimated SIL or HydRust Host acceptance.
/// </summary>
[Collection("RuntimeAutonomyHost")]
public sealed class ProcessEndToEndTests
{
    private static int AllocateFreeLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static string FindRepoRoot()
    {
        string dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8; i++)
        {
            if (File.Exists(Path.Combine(dir, "Hydronom.sln")))
                return dir;
            dir = Directory.GetParent(dir)?.FullName ?? throw new DirectoryNotFoundException();
        }
        throw new DirectoryNotFoundException("Could not locate Hydronom.sln.");
    }

    private static void CopyDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (string file in Directory.GetFiles(sourceDir))
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: true);
        foreach (string sub in Directory.GetDirectories(sourceDir))
            CopyDirectory(sub, Path.Combine(destDir, Path.GetFileName(sub)));
    }

    [Fact]
    public async Task RealRuntimeAndGatewayProcesses_ExecuteArmGoToPointProgressStopAndExitZeroCleanly()
    {
        string repoRoot = FindRepoRoot();
        string runtimeBin = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "bin", "Release", "net8.0");
        string gatewayDll = Path.Combine(repoRoot, "src", "HydronomOps.Gateway", "bin", "Release", "net8.0", "HydronomOps.Gateway.dll");

        Assert.True(File.Exists(Path.Combine(runtimeBin, "Hydronom.Runtime.dll")), "Build Hydronom.Runtime in Release first.");
        Assert.True(File.Exists(gatewayDll), "Build HydronomOps.Gateway in Release first.");

        int runtimeCmdPort = AllocateFreeLoopbackPort();
        int runtimeTelemetryPort = AllocateFreeLoopbackPort();
        int gatewayPort = AllocateFreeLoopbackPort();
        string tempWork = Path.Combine(Path.GetTempPath(), "hydronom_proc_e2e_" + Guid.NewGuid().ToString("N"));
        CopyDirectory(runtimeBin, tempWork);

        string overlayConfigPath = Path.Combine(tempWork, "Configs", "zz-proc-e2e.json");
        var overlayConfig = new
        {
            Simulation = new { Mode = "Sim", AllowExternalPoseOverride = false },
            SensorSource = new
            {
                Type = "TcpJson",
                PreferExternal = false,
                TcpJson = new { Host = "127.0.0.1", Port = runtimeTelemetryPort, FreshMs = 300 }
            },
            VehicleProfile = new
            {
                Enabled = true,
                ProfilesRoot = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles"),
                ProfileId = "hydronom_surface_mk1",
                VehicleId = "hydronom-surface-e2e"
            },
            ScenarioRuntime = new { Enabled = false },
            MotorController = new { Type = "Mock" },
            AI = new { Provider = "disabled" },
            Control = new { CommandServer = new { Host = "127.0.0.1", Port = runtimeCmdPort } },
            Runtime = new
            {
                TickMs = 20,
                UseSyntheticStateWhenNoExternal = true,
                Cognition = new { Enabled = false },
                TelemetrySummary = new
                {
                    Enabled = true,
                    VehicleId = "hydronom-surface-e2e",
                    Every = 1,
                    EnableDefaultSimSensors = true
                }
            }
        };
        File.WriteAllText(overlayConfigPath, JsonSerializer.Serialize(overlayConfig), Encoding.UTF8);

        Process? runtimeProc = null;
        Process? gatewayProc = null;
        var rtOut = new StringBuilder();
        var rtErr = new StringBuilder();
        var gwErr = new StringBuilder();

        try
        {
            // 1. Start real Hydronom.Runtime.dll process
            var rtPsi = new ProcessStartInfo
            {
                FileName = "dotnet",
                WorkingDirectory = tempWork,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            rtPsi.ArgumentList.Add("Hydronom.Runtime.dll");
            rtPsi.Environment["HYDRONOM_STOP_ON_STDIN_EOF"] = "1";
            string commandKey = CommandServerAuthenticatedEnvelope.CreateEphemeralTestKey();
            rtPsi.Environment[CommandServerOptions.DefaultHmacKeyEnvVar] = commandKey;
            byte[] commandKeyBytes = CommandServerAuthenticatedEnvelope.ResolveKeyBytes(commandKey);
            const string vehicleId = "hydronom-surface-mk1";

            runtimeProc = Process.Start(rtPsi)!;
            runtimeProc.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (rtOut) rtOut.AppendLine(e.Data); };
            runtimeProc.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (rtErr) rtErr.AppendLine(e.Data); };
            runtimeProc.BeginOutputReadLine();
            runtimeProc.BeginErrorReadLine();

            // Wait until Runtime CommandServer accepts TCP connections
            bool runtimeListening = false;
            for (int i = 0; i < 60; i++)
            {
                if (runtimeProc.HasExited)
                    Assert.Fail($"Runtime exited early (code={runtimeProc.ExitCode}): {rtErr}");
                try
                {
                    using var probe = new TcpClient();
                    await probe.ConnectAsync("127.0.0.1", runtimeCmdPort);
                    runtimeListening = true;
                    break;
                }
                catch (SocketException)
                {
                    await Task.Delay(100);
                }
            }
            Assert.True(runtimeListening, "Runtime TCP CommandServer did not open in time.");

            // 2. Start real HydronomOps.Gateway.dll process wired to Runtime's ephemeral TCP port
            var gwPsi = new ProcessStartInfo
            {
                FileName = "dotnet",
                WorkingDirectory = Path.GetDirectoryName(gatewayDll)!,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            gwPsi.ArgumentList.Add(gatewayDll);
            gwPsi.ArgumentList.Add("--urls");
            gwPsi.ArgumentList.Add($"http://127.0.0.1:{gatewayPort}");
            gwPsi.ArgumentList.Add($"--RuntimeTcp:Host=127.0.0.1");
            gwPsi.ArgumentList.Add($"--RuntimeTcp:Port={runtimeTelemetryPort}");
            gwPsi.ArgumentList.Add($"--RuntimeTcp:ReconnectDelayMs=200");
            gwPsi.Environment["HYDRONOM_STOP_ON_STDIN_EOF"] = "1";

            gatewayProc = Process.Start(gwPsi)!;
            gatewayProc.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (gwErr) gwErr.AppendLine(e.Data); };
            gatewayProc.BeginOutputReadLine();
            gatewayProc.BeginErrorReadLine();

            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{gatewayPort}"), Timeout = TimeSpan.FromSeconds(3) };

            // Wait for Gateway to connect to Runtime and expose live RuntimeStatusV1 + IsSimulated=true in snapshot
            RuntimeStatusV1? status = null;
            bool sawSimulatedSnapshot = false;
            for (int i = 0; i < 60; i++)
            {
                if (gatewayProc.HasExited)
                    Assert.Fail($"Gateway exited early (code={gatewayProc.ExitCode}): {gwErr}");
                try
                {
                    var resp = await http.GetAsync("/api/v1/runtime/status");
                    if (resp.IsSuccessStatusCode)
                    {
                        var body = await resp.Content.ReadAsStringAsync();
                        var parsed = JsonSerializer.Deserialize<RuntimeStatusV1>(body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                        if (parsed is not null && parsed.IsValid() && parsed.RuntimeConnected && parsed.ReceivedMessages > 0)
                        {
                            status = parsed;
                            var snapRaw = await http.GetStringAsync("/snapshot");
                            if (snapRaw.Contains("\"isSimulated\":true", StringComparison.OrdinalIgnoreCase))
                            {
                                sawSimulatedSnapshot = true;
                                break;
                            }
                        }
                    }
                }
                catch
                {
                    // retry
                }
                await Task.Delay(150);
            }
            Assert.NotNull(status);
            Assert.True(status!.RuntimeConnected, "Gateway RuntimeStatusV1 must report RuntimeConnected=true.");
            Assert.True(sawSimulatedSnapshot, "Gateway snapshot must report IsSimulated=true.");

            // 3. Drive real mission over TCP CommandServer: Arm -> GoToPoint(3.0, 0.0, 0.0)
            using (var cmdClient = new TcpClient())
            {
                await cmdClient.ConnectAsync("127.0.0.1", runtimeCmdPort);
                using var stream = cmdClient.GetStream();
                using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
                using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };

                // Read CommandServer hello banner
                string? hello = await reader.ReadLineAsync();
                Assert.NotNull(hello);

                await writer.WriteLineAsync(CommandServerAuthenticatedEnvelope.SignJson("{\"type\":\"Arm\"}", vehicleId, commandKeyBytes));
                _ = await reader.ReadLineAsync();
                await writer.WriteLineAsync(CommandServerAuthenticatedEnvelope.SignJson("{\"type\":\"GoToPoint\",\"target\":{\"x\":3.0,\"y\":0.0,\"z\":0.0}}", vehicleId, commandKeyBytes));
                _ = await reader.ReadLineAsync();

                // 4. Observe forward position progression & arrival through Gateway /api/snapshot
                double maxObservedX = double.MinValue;
                bool arrived = false;
                for (int i = 0; i < 120; i++)
                {
                    var snapJson = await http.GetStringAsync("/snapshot");
                    using var doc = JsonDocument.Parse(snapJson);
                    if (doc.RootElement.TryGetProperty("vehicleTelemetry", out var veh) &&
                        veh.ValueKind == JsonValueKind.Object &&
                        veh.TryGetProperty("x", out var xProp) &&
                        xProp.TryGetDouble(out double x))
                    {
                        if (x > maxObservedX) maxObservedX = x;
                        if (x >= 1.8)
                        {
                            var vm = new Hydronom.Studio.Client.ViewModels.StudioShellViewModel();
                            var scene = vm.ObserveSimulation(doc.RootElement, DateTimeOffset.UtcNow, VizSceneDomainV1.SurfaceSea);
                            Assert.Equal(x, Assert.Single(scene.Vehicles).X);
                            Assert.True(scene.IsValid());
                            arrived = true;
                            break;
                        }
                    }
                    await Task.Delay(100);
                }

                Assert.True(arrived, $"Vehicle did not advance sufficiently toward (3,0,0) via Gateway telemetry; maxObservedX={maxObservedX:F2}");

                // 5. Send STOP + Disarm
                await writer.WriteLineAsync(CommandServerAuthenticatedEnvelope.SignJson("{\"type\":\"Stop\"}", vehicleId, commandKeyBytes));
                _ = await reader.ReadLineAsync();
                await writer.WriteLineAsync(CommandServerAuthenticatedEnvelope.SignJson("{\"type\":\"Disarm\"}", vehicleId, commandKeyBytes));
                _ = await reader.ReadLineAsync();
                await Task.Delay(150);
            }

            // 6. Graceful shutdown via stdin EOF -> BOTH processes MUST exit cleanly with exit code 0!
            gatewayProc.StandardInput.Close();
            runtimeProc.StandardInput.Close();

            Assert.True(gatewayProc.WaitForExit(8_000), "Gateway did not shut down cleanly.");
            Assert.True(runtimeProc.WaitForExit(8_000), "Runtime did not shut down cleanly.");
            Assert.Equal(0, gatewayProc.ExitCode);
            Assert.Equal(0, runtimeProc.ExitCode);
        }
        finally
        {
            if (gatewayProc is not null)
            {
                try { if (!gatewayProc.HasExited) { gatewayProc.Kill(true); gatewayProc.WaitForExit(2_000); } } catch { }
                gatewayProc.Dispose();
            }
            if (runtimeProc is not null)
            {
                try { if (!runtimeProc.HasExited) { runtimeProc.Kill(true); runtimeProc.WaitForExit(2_000); } } catch { }
                runtimeProc.Dispose();
            }
            try { if (Directory.Exists(tempWork)) Directory.Delete(tempWork, recursive: true); } catch { }
        }
    }
    [Fact]
    public async Task StudioRoute_DrivesIsolatedRuntime_AndRoundTripsSimulationFrames()
    {
        var root = FindRepoRoot();
        var runtime = Path.Combine(root, "src", "Hydronom.Runtime", "bin", "Release", "net8.0", "Hydronom.Runtime.dll");
        var vm = new Hydronom.Studio.Client.ViewModels.StudioShellViewModel();
        const string profile = "hydronom_usv_mavera_2026";
        Assert.Throws<InvalidDataException>(() => vm.PrepareSilRoute(profile, "8,1,0", "4"));
        Assert.Throws<InvalidDataException>(() => vm.PrepareSilRoute(profile, "8,1,0", "NaN"));
        var route = vm.PrepareSilRoute(profile, "8,1,0", "20");
        await using var session = new Hydronom.Studio.Client.SilRouteSession(runtime, route);
        using var deadline = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(45));
        bool sawAuto = false;
        for (int i = 1; i <= 101; i++)
        {
            var step = (await session.StepAsync(deadline.Token))!;
            Assert.Equal(i, step.Sequence);
            sawAuto |= step.ControlMode == "AUTO";
            var frame = vm.ObserveLocal(step, VizSceneDomainV1.SurfaceSea);
            Assert.True(frame.IsValid());
            Assert.True(Assert.Single(frame.Vehicles).IsSimulated);
        }
        Assert.True(sawAuto);
        Assert.True(vm.History.Last().Vehicles[0].X > 1);
        var output = Environment.GetEnvironmentVariable("HYDRONOM_SCENE_CAPTURE");
        string file = output ?? Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.ndjson");
        try
        {
            using (var writer = new StreamWriter(File.Open(file, FileMode.CreateNew)))
                foreach (var scene in vm.History) writer.WriteLine(scene.ToCanonicalJson());
            vm.LoadReplay(file);
            Assert.Equal(101, vm.Replay.Count);
            Assert.Equal(vm.History.Last().Vehicles[0], vm.Replay[100].Vehicles[0]);
        }
        finally { if (output == null) File.Delete(file); }
    }

    /// <summary>Depth targets with holds run in the real Runtime for the underwater vehicle, in simulated time and with the same result twice.</summary>
    [Fact]
    public async Task StudioDepthMission_CompletesInTheRealRuntime_AndRepeats()
    {
        var runtime = Path.Combine(FindRepoRoot(), "src", "Hydronom.Runtime", "bin", "Release", "net8.0", "Hydronom.Runtime.dll");
        SilLegV2[] legs = [new(SilLegKindV2.Vertical, 0, 0, -5), new(SilLegKindV2.Vertical, 0, 0, -2, 3), new(SilLegKindV2.Vertical, 0, 0, 0)];
        async Task<SilObservationV1[]> Dive()
        {
            await using var session = new Hydronom.Studio.Client.SilRouteSession(runtime, new SilMissionV2(2, "hydronom_uuv_main_2026", 20, -10, 1, legs));
            using var deadline = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(60));
            var seen = new List<SilObservationV1>();
            while (seen.Count < 1200 && seen.LastOrDefault()?.Detail!.Task.Completed != true) seen.Add((await session.StepAsync(deadline.Token))!);
            return seen.ToArray();
        }
        var runs = await Task.WhenAll(Dive(), Dive());
        var first = runs[0];
        Assert.True(first[^1].Detail!.Task.Completed);
        Assert.True(first.Min(s => s.Position.Z) < -3.5);
        Assert.InRange(first[^1].Position.Z, -1.5, 0.5);
        var gate = first[^1].Detail!.Gate!;
        Assert.True(gate.Authorized && gate.Objective == "DepthHold");
        Assert.InRange(first.Count(s => s.Detail!.Task is { WaypointIndex: 1, Phase: "Arrived" }) * 0.05, 3, 5);
        Assert.Equal(first.Select(s => s.Position), runs[1].Select(s => s.Position));
    }

    /// <summary>A leg tolerance changes where the real Runtime counts a waypoint as reached, but never below the Runtime's own threshold.</summary>
    [Fact]
    public async Task StudioWaypointTolerance_ReachesTheTaskAuthority()
    {
        var runtime = Path.Combine(FindRepoRoot(), "src", "Hydronom.Runtime", "bin", "Release", "net8.0", "Hydronom.Runtime.dll");
        async Task<double> LastDistanceToFirstPoint(double? tolerance)
        {
            SilLegV2[] legs = [new(SilLegKindV2.Waypoint, 8, 0, 0, 0, tolerance), new(SilLegKindV2.Waypoint, 14, 4, 0)];
            await using var session = new Hydronom.Studio.Client.SilRouteSession(runtime, new SilMissionV2(2, "hydronom_usv_mavera_2026", 30, 0, 0, legs));
            using var deadline = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(60));
            double last = double.NaN;
            for (int i = 0; i < 800; i++)
            {
                var task = (await session.StepAsync(deadline.Token))!.Detail!.Task;
                if (task.WaypointIndex > 0) return last;
                last = task.DistanceToWaypointM ?? double.NaN;
            }
            throw new InvalidOperationException("The first waypoint was not reached.");
        }
        var distances = await Task.WhenAll(LastDistanceToFirstPoint(null), LastDistanceToFirstPoint(0.3), LastDistanceToFirstPoint(2.5));
        // One rule (docs/autonomy/ARRIVAL_RULE.md): the point is passed at the given tolerance, 0.75 m when the mission states none.
        // The last distance before that is outside by at most the way of one decision period.
        double[] tolerances = [0.75, 0.3, 2.5];
        for (int i = 0; i < tolerances.Length; i++) Assert.InRange(distances[i], tolerances[i], tolerances[i] + 0.2);
    }

    /// <summary>
    /// Negative test for the early completion of the VTOL. It used to report the end of a climb at 4 to 6 m/s while it flew through the target.
    /// A vertical leg ends only at a speed that keeps the vehicle there. Then it stays there, and no change of leg takes its lift away.
    /// </summary>
    [Theory]
    [InlineData("hydronom_vtol_demirag_2026", new[] { 5.0 })]
    [InlineData("hydronom_vtol_demirag_2026", new[] { 5.0, 2.0 })]
    [InlineData("hydronom_vtol_demirag_2026", new[] { 2.0, 5.0 })]
    [InlineData("hydronom_uav_quad_ref", new[] { 5.0, 2.0 })] // Refused until package 04 because the profile has no yaw moment.
    public async Task VerticalLegs_EndAtRestAndTheVehicleStaysThere(string profile, double[] heights)
    {
        var runtime = Path.Combine(FindRepoRoot(), "src", "Hydronom.Runtime", "bin", "Release", "net8.0", "Hydronom.Runtime.dll");
        await using var session = new Hydronom.Studio.Client.SilRouteSession(runtime, new SilMissionV2(2, profile, 30, 0, 10,
            [.. heights.Select(z => new SilLegV2(SilLegKindV2.Vertical, 0, 0, z))]));
        using var deadline = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(60));
        const double tolerance = 0.75, speedLimit = 0.5, estimateNoise = 0.2;
        int leg = 0, stepsAfterEnd = 0;
        bool airborne = false;
        while (stepsAfterEnd < 100)
        {
            var step = (await session.StepAsync(deadline.Token))!;
            var detail = step.Detail!;
            Assert.True(step.Seconds < 30, $"leg {leg} was not reached");
            airborne |= step.Position.Z > 0.25;
            if (airborne) Assert.True(detail.Allocation?.Achieved.Fz > 0, $"no lift at {step.Seconds:F2} s, height {step.Position.Z:F2} m");
            int now = detail.Task.Completed ? heights.Length : detail.Task.WaypointIndex;
            if (now > leg)
            {
                Assert.InRange(step.Position.Z, heights[leg] - tolerance - 0.1, heights[leg] + tolerance + 0.1);
                Assert.InRange(Math.Abs(detail.VelocityWorldMps.Z), 0, speedLimit + estimateNoise);
                leg = now;
            }
            if (!detail.Task.Completed) continue;
            stepsAfterEnd++;
            Assert.InRange(step.Position.Z, heights[^1] - tolerance - 0.1, heights[^1] + tolerance + 0.1);
        }
    }

    /// <summary>
    /// The sailboat mission of Studio in both wind directions. Until package 04 the yaw rate reached the sail physics in deg/s instead of rad/s
    /// and no path but the session runner had a sail plan, so the vehicle missed the first point and stopped in the no-go zone.
    /// </summary>
    [Theory]
    [InlineData(5.0)]
    [InlineData(-5.0)]
    public async Task Sailboat_CompletesTheStudioRoute_DownwindAndUpwind(double windNorthMps)
    {
        var runtime = Path.Combine(FindRepoRoot(), "src", "Hydronom.Runtime", "bin", "Release", "net8.0", "Hydronom.Runtime.dll");
        SilLegV2[] legs = [new(SilLegKindV2.Waypoint, 10, 0, 0), new(SilLegKindV2.Waypoint, 16, 6, 0), new(SilLegKindV2.Waypoint, 8, 12, 0)];
        await using var session = new Hydronom.Studio.Client.SilRouteSession(runtime,
            new SilMissionV2(2, "hydronom_sailboat_yelkin_2026", 40, 0, 0, legs, new SilEnvironmentV1(0, 0, windNorthMps)));
        using var deadline = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(90));
        SilObservationV1 last = (await session.StepAsync(deadline.Token))!;
        while (!last.Detail!.Task.Completed && last.Seconds < 120) last = (await session.StepAsync(deadline.Token))!;
        Assert.True(last.Detail.Task.Completed, $"wind {windNorthMps}: waypoint {last.Detail.Task.WaypointIndex} at {last.Seconds:F0} s");
    }

    /// <summary>Every sample project that ships with Studio is completed by the real Runtime inside its own limits.</summary>
    [Fact]
    public async Task ShippedSampleProjects_CompleteInTheRealRuntime()
    {
        string root = FindRepoRoot(), runtime = Path.Combine(root, "src", "Hydronom.Runtime", "bin", "Release", "net8.0", "Hydronom.Runtime.dll");
        string[] files = Directory.GetFiles(Path.Combine(root, "src", "Hydronom.Studio", "Samples"), "*" + Hydronom.Studio.Client.Projects.StudioProject.FileExtension);
        Assert.NotEmpty(files);
        await Task.WhenAll(files.Select(async file =>
        {
            var project = Hydronom.Studio.Client.Projects.StudioProject.Load(file);
            Assert.Empty(project.Problems());
            var run = new Hydronom.Studio.Client.Simulation.SimulationRun(project.ToMission(), 0.1, DateTimeOffset.UnixEpoch) { World = project.World };
            await using var session = new Hydronom.Studio.Client.SilRouteSession(runtime, run.Mission);
            using var deadline = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(100));
            while (run.EndSeconds < project.TimeLimitSeconds && run.Last?.Detail!.Task.Completed != true) run.Append((await session.StepAsync(deadline.Token))!);
            Assert.True(run.Last!.Detail!.Task.Completed, Path.GetFileName(file));
            var world = Hydronom.Studio.Client.Simulation.WorldEvaluation.Of(run);
            Assert.True(world.GatesPassed == world.GateCount && world.StartedInZone != false && world.EndedInFinish != false, $"{Path.GetFileName(file)}: {world}");
        }));
    }

    /// <summary>The Runtime judges the shipped packages; an underwater vehicle without a position fix cannot follow XYZ points.</summary>
    [Fact]
    public async Task ProfileReport_TellsWhichLegsTheRuntimeAccepts()
    {
        var runtime = Path.Combine(FindRepoRoot(), "src", "Hydronom.Runtime", "bin", "Release", "net8.0", "Hydronom.Runtime.dll");
        var inspector = new Hydronom.Studio.Client.Simulation.RuntimeProfileInspector(runtime);
        static bool Can(SilProfileReportV2 r, SilLegKindV2 k) => r.Legs.Single(l => l.Kind == k).Supported;
        var underwater = await inspector.InspectAsync("hydronom_uuv_main_2026", null, default);
        Assert.True(underwater.Valid && Can(underwater, SilLegKindV2.Vertical) && !Can(underwater, SilLegKindV2.Waypoint));
        var surface = await inspector.InspectAsync("hydronom_usv_mavera_2026", null, default);
        Assert.True(surface.Valid && Can(surface, SilLegKindV2.Waypoint) && !Can(surface, SilLegKindV2.Vertical) && !Can(surface, SilLegKindV2.Takeoff));
        Assert.False((await inspector.InspectAsync("missing", null, default)).Valid);
    }

    /// <summary>The sample project that Studio opens first must finish its mission in the real Runtime and replay identically.</summary>
    [Fact]
    public async Task StudioMaveraSample_CompletesInTheRealRuntime_AndReplaysFromItsRecording()
    {
        var runtime = Path.Combine(FindRepoRoot(), "src", "Hydronom.Runtime", "bin", "Release", "net8.0", "Hydronom.Runtime.dll");
        string home = Path.Combine(Path.GetTempPath(), $"hydronom-studio-{Guid.NewGuid():N}");
        try
        {
            var gate = new object();
            await using var app = new Hydronom.Studio.Client.ViewModels.StudioAppViewModel(
                new Hydronom.Studio.Client.Projects.StudioPaths(home, Path.Combine(home, "preferences.json")), runtime, action => { lock (gate) action(); });
            app.OpenSample();
            app.Speed = Hydronom.Studio.Client.Simulation.SimulationController.MaximumSpeed;
            app.StartCommand.Execute();
            for (int i = 0; i < 900 && app.Recordings.Count == 0; i++) await Task.Delay(100);

            var result = app.Run!.Summarize();
            Assert.True(result.Outcome == Hydronom.Studio.Client.Simulation.SimulationOutcome.MissionCompleted, $"{result}");
            Assert.Equal(4, result.WaypointsReached);
            Assert.False(result.CollisionEnvelopeEntered);
            Assert.False(result.LeftGeofence);
            Assert.Contains(Enumerable.Range(0, app.Run.Count), i => app.Run[i].Detail?.Twin != null);
            var last = app.Run.Last!;
            app.OpenRecordingCommand.Execute();
            for (int i = 0; i < 300 && !app.ViewingRecording; i++) await Task.Delay(50); // Long recordings load in the background.
            Assert.True(app.ViewingRecording);
            Assert.Equal((last.Seconds, last.Position, last.YawDeg), (app.Run!.Last!.Seconds, app.Run.Last.Position, app.Run.Last.YawDeg));
            Assert.Equal(result, app.Run.Summarize());
        }
        finally { if (Directory.Exists(home)) Directory.Delete(home, true); }
    }
}
