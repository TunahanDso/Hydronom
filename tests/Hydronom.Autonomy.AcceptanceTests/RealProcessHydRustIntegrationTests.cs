using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Contracts;
using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Views;
using Hydronom.Runtime.Execution;
using Xunit;
using Xunit.Abstractions;

namespace Hydronom.Autonomy.AcceptanceTests;

/// <summary>
/// HYD-ADT-08 — Real Multi-Process Production Integration Tests:
/// Simulated Sensors -> Hydronom Runtime (Fusion, World/Task, Decision, ActiveDigitalTwin, Control, SafetyLimiter, Gate)
/// -> Binary HydroLink HR/2 -> Separate OS <c>hydrust-host</c> Process (ConstrainedAllocator, SessionVetoMachine, FinalOutputGuard)
/// -> Virtual Actuators (OutputDomain=VirtualSimulation, ZERO physical hardware)
/// -> Simulation Physics -> New Simulated Sensor Observations -> Live TCP Ops Telemetry &amp; Gateway.
///
/// Every scenario executes REAL separate OS processes (<c>Hydronom.Runtime.dll</c> + <c>hydrust-host</c>,
/// plus <c>HydronomOps.Gateway.dll</c> on Mavera) — never in-process class-only simulation shortcuts.
/// </summary>
[Collection("RuntimeAutonomyHost")]
public sealed class RealProcessHydRustIntegrationTests
{
    private readonly ITestOutputHelper _output;

    public RealProcessHydRustIntegrationTests(ITestOutputHelper output)
    {
        _output = output;
    }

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

    private static readonly object HydRustBuildSync = new();
    private static string? _cachedHydRustHostPath;

    private static string ResolveHydRustHostBinary(string repoRoot)
    {
        lock (HydRustBuildSync)
        {
            if (_cachedHydRustHostPath is not null && File.Exists(_cachedHydRustHostPath))
                return _cachedHydRustHostPath;

            string exe = OperatingSystem.IsWindows() ? "hydrust-host.exe" : "hydrust-host";
            string[] candidates =
            {
                Path.Combine(repoRoot, "hydrust", "target", "release", exe),
                Path.Combine(repoRoot, "hydrust", "target", "debug", exe)
            };
            foreach (string c in candidates)
            {
                if (File.Exists(c))
                {
                    _cachedHydRustHostPath = c;
                    return c;
                }
            }

            var psi = new ProcessStartInfo
            {
                FileName = "cargo",
                WorkingDirectory = repoRoot,
                UseShellExecute = false,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("build");
            psi.ArgumentList.Add("--manifest-path");
            psi.ArgumentList.Add(Path.Combine("hydrust", "Cargo.toml"));
            psi.ArgumentList.Add("-p");
            psi.ArgumentList.Add("hydrust-host");
            psi.ArgumentList.Add("--locked");

            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to invoke cargo build for hydrust-host.");
            string stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit(120_000);
            if (proc.ExitCode != 0)
                throw new InvalidOperationException($"cargo build -p hydrust-host failed (code={proc.ExitCode}): {stderr}");

            string built = Path.Combine(repoRoot, "hydrust", "target", "debug", exe);
            if (!File.Exists(built))
                throw new FileNotFoundException("hydrust-host binary missing after cargo build.", built);

            _cachedHydRustHostPath = built;
            return built;
        }
    }

    private static void CopyDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (string file in Directory.GetFiles(sourceDir))
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: true);
        foreach (string sub in Directory.GetDirectories(sourceDir))
            CopyDirectory(sub, Path.Combine(destDir, Path.GetFileName(sub)));
    }

    private sealed record TelemetryObservation(
        int? HydRustPid,
        bool HydRustEnabled,
        bool HydRustRunning,
        bool HydRustFaultLatched,
        string HydRustLastFaultReason,
        long HydRustCommandCount,
        long CSharpAllocatorCallCount,
        bool HydRustNeutralized,
        byte ExecutorStateCode,
        byte OutputDomainCode,
        byte ChannelCount,
        ulong StepElapsedNs,
        string HydRustReason,
        double ForceX,
        double ForceY,
        double ForceZ,
        double TorqueZ,
        string TwinMode,
        long DecisionTruthReadCount,
        bool SilProposalChanged,
        string SilProposalReason,
        string ConsumedIntentKind,
        string ConsumedIntentReason);

    private sealed record VehicleTelemetrySample(
        string VehicleProfileId,
        double X,
        double Y,
        double Z,
        double YawDeg,
        double Speed);

    private sealed class LiveRuntimeProcessHarness : IAsyncDisposable
    {
        public Process RuntimeProcess { get; }
        public int CommandPort { get; }
        public int TelemetryPort { get; }
        public string TempWorkDir { get; }
        private readonly StringBuilder _stdout = new();
        private readonly StringBuilder _stderr = new();
        private readonly object _logLock = new();

        public string StdoutLog { get { lock (_logLock) return _stdout.ToString(); } }
        public string StderrLog { get { lock (_logLock) return _stderr.ToString(); } }

        private LiveRuntimeProcessHarness(Process proc, int cmdPort, int telPort, string tempDir)
        {
            RuntimeProcess = proc;
            CommandPort = cmdPort;
            TelemetryPort = telPort;
            TempWorkDir = tempDir;
        }

        public static async Task<LiveRuntimeProcessHarness> LaunchAsync(
            string repoRoot,
            string hydRustHostExe,
            string profileId,
            string twinMode = "Shadow",
            double? silEnergyWh = null,
            double? windNorthMps = null,
            bool localVirtualArm = true,
            int readTimeoutMs = 1500,
            int tickMs = 40)
        {
            string runtimeBin = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "bin", "Release", "net8.0");
            Assert.True(File.Exists(Path.Combine(runtimeBin, "Hydronom.Runtime.dll")),
                "Hydronom.Runtime.dll (Release) must be built before running process E2E tests.");

            string profilesRoot = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
            var profile = new VehicleProfileJsonLoader()
                .LoadProfilesFromRoot(profilesRoot, failOnInvalid: true)
                .Single(p => string.Equals(p.Identity.ProfileId, profileId, StringComparison.OrdinalIgnoreCase));

            int cmdPort = AllocateFreeLoopbackPort();
            int telPort = AllocateFreeLoopbackPort();
            string tempWork = Path.Combine(Path.GetTempPath(), $"hydronom_hr_proc_{Guid.NewGuid():N}");
            CopyDirectory(runtimeBin, tempWork);

            var overlay = new Dictionary<string, object?>
            {
                ["Simulation"] = new Dictionary<string, object?>
                {
                    ["Mode"] = "Sim",
                    ["AllowExternalPoseOverride"] = false,
                    ["WindNorthMps"] = windNorthMps?.ToString(System.Globalization.CultureInfo.InvariantCulture)
                },
                ["SensorSource"] = new
                {
                    Type = "TcpJson",
                    PreferExternal = false,
                    TcpJson = new { Host = "127.0.0.1", Port = telPort, FreshMs = 400 }
                },
                ["VehicleProfile"] = new
                {
                    Enabled = true,
                    ProfilesRoot = profilesRoot,
                    ProfileId = profile.Identity.ProfileId,
                    VehicleId = profile.Identity.VehicleId,
                    SensorSource = "Profile"
                },
                ["Execution"] = new
                {
                    HydRustHost = new
                    {
                        Enabled = true,
                        ExecutablePath = hydRustHostExe,
                        ExecutorId = "hydrust-e2e-01",
                        LocalVirtualArm = localVirtualArm,
                        StepBudgetUs = 4000,
                        ReadTimeoutMs = readTimeoutMs,
                        SessionId = 7001,
                        SessionEpoch = 1
                    }
                },
                ["ActiveDigitalTwin"] = new Dictionary<string, object?>
                {
                    ["Mode"] = twinMode,
                    ["SilEnergyWh"] = silEnergyWh?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["RolloutDeadlineMs"] = "100"
                },
                ["ScenarioRuntime"] = new { Enabled = false },
                ["MotorController"] = new { Type = "Mock" },
                ["AI"] = new { Provider = "disabled" },
                ["Control"] = new { CommandServer = new { Host = "127.0.0.1", Port = cmdPort } },
                ["Runtime"] = new
                {
                    TickMs = tickMs,
                    DecisionStateMode = "EstimatedOnly",
                    EnforceMissionObservability = true,
                    UseSyntheticStateWhenNoExternal = true,
                    Cognition = new { Enabled = false },
                    TelemetrySummary = new
                    {
                        Enabled = true,
                        VehicleId = profile.Identity.VehicleId,
                        Every = 1,
                        RandomSeed = 1337,
                        EnableDefaultSimSensors = true
                    }
                }
            };

            string overlayPath = Path.Combine(tempWork, "Configs", "zz-hydrust-e2e.json");
            File.WriteAllText(overlayPath, JsonSerializer.Serialize(overlay), Encoding.UTF8);

            var psi = new ProcessStartInfo
            {
                FileName = "dotnet",
                WorkingDirectory = tempWork,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("Hydronom.Runtime.dll");
            psi.Environment["HYDRONOM_STOP_ON_STDIN_EOF"] = "1";

            var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start Hydronom.Runtime.dll.");
            var harness = new LiveRuntimeProcessHarness(proc, cmdPort, telPort, tempWork);
            proc.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (harness._logLock) harness._stdout.AppendLine(e.Data); };
            proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (harness._logLock) harness._stderr.AppendLine(e.Data); };
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            bool listening = false;
            for (int i = 0; i < 80; i++)
            {
                if (proc.HasExited)
                    throw new InvalidOperationException($"Runtime exited early (code={proc.ExitCode}).\nSTDOUT:\n{harness.StdoutLog}\nSTDERR:\n{harness.StderrLog}");
                try
                {
                    using var probe = new TcpClient();
                    await probe.ConnectAsync("127.0.0.1", cmdPort);
                    listening = true;
                    break;
                }
                catch (SocketException)
                {
                    await Task.Delay(75);
                }
            }
            Assert.True(listening, $"Runtime CommandServer did not open on port {cmdPort}.\nSTDOUT:\n{harness.StdoutLog}\nSTDERR:\n{harness.StderrLog}");
            return harness;
        }

        public async Task<string> SendCommandAsync(string jsonLine)
        {
            using var client = new TcpClient();
            await client.ConnectAsync("127.0.0.1", CommandPort);
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
            using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            string? hello = await reader.ReadLineAsync(cts.Token);
            Assert.NotNull(hello);

            await writer.WriteLineAsync(jsonLine);
            string? ack = await reader.ReadLineAsync(cts.Token);
            return ack ?? string.Empty;
        }

        public async Task<(List<TelemetryObservation> ActuatorFrames, List<VehicleTelemetrySample> VehicleFrames)> CollectTelemetryUntilAsync(
            Func<List<TelemetryObservation>, List<VehicleTelemetrySample>, bool> stopCondition,
            TimeSpan timeout)
        {
            var actFrames = new List<TelemetryObservation>();
            var vehFrames = new List<VehicleTelemetrySample>();

            using var client = new TcpClient();
            await client.ConnectAsync("127.0.0.1", TelemetryPort);
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
            using var cts = new CancellationTokenSource(timeout);

            try
            {
                while (!cts.IsCancellationRequested)
                {
                    string? line = await reader.ReadLineAsync(cts.Token);
                    if (line is null) break;
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (!root.TryGetProperty("type", out var typeProp)) continue;
                    string? typeName = typeProp.GetString();

                    if (typeName == "RuntimeActuatorState" &&
                        root.TryGetProperty("hydRustHost", out var hr) &&
                        root.TryGetProperty("digitalTwin", out var dt) &&
                        root.TryGetProperty("forceBody", out var fb) &&
                        root.TryGetProperty("torqueBody", out var tb))
                    {
                        int? pid = hr.TryGetProperty("pid", out var pidProp) && pidProp.ValueKind == JsonValueKind.Number
                            ? pidProp.GetInt32()
                            : null;
                        var obs = new TelemetryObservation(
                            HydRustPid: pid,
                            HydRustEnabled: hr.GetProperty("enabled").GetBoolean(),
                            HydRustRunning: hr.GetProperty("running").GetBoolean(),
                            HydRustFaultLatched: hr.GetProperty("faultLatched").GetBoolean(),
                            HydRustLastFaultReason: hr.GetProperty("lastFaultReason").GetString() ?? "",
                            HydRustCommandCount: hr.GetProperty("commandCount").GetInt64(),
                            CSharpAllocatorCallCount: hr.GetProperty("csharpAllocatorCallCount").GetInt64(),
                            HydRustNeutralized: hr.GetProperty("neutralized").GetBoolean(),
                            ExecutorStateCode: hr.GetProperty("executorStateCode").GetByte(),
                            OutputDomainCode: hr.GetProperty("outputDomainCode").GetByte(),
                            ChannelCount: hr.GetProperty("channelCount").GetByte(),
                            StepElapsedNs: hr.GetProperty("stepElapsedNs").GetUInt64(),
                            HydRustReason: hr.GetProperty("diagnosticReason").GetString() ?? "",
                            ForceX: fb.GetProperty("x").GetDouble(),
                            ForceY: fb.GetProperty("y").GetDouble(),
                            ForceZ: fb.GetProperty("z").GetDouble(),
                            TorqueZ: tb.GetProperty("z").GetDouble(),
                            TwinMode: dt.GetProperty("mode").GetString() ?? "",
                            DecisionTruthReadCount: dt.GetProperty("decisionTruthReadCount").GetInt64(),
                            SilProposalChanged: dt.GetProperty("silProposalChanged").GetBoolean(),
                            SilProposalReason: dt.GetProperty("silProposalReason").GetString() ?? "",
                            ConsumedIntentKind: dt.GetProperty("consumedIntentKind").GetString() ?? "",
                            ConsumedIntentReason: dt.GetProperty("consumedIntentReason").GetString() ?? "");
                        actFrames.Add(obs);
                    }
                    else if (typeName == "RuntimeTelemetry" &&
                             root.TryGetProperty("x", out var xProp) &&
                             root.TryGetProperty("y", out var yProp) &&
                             root.TryGetProperty("z", out var zProp) &&
                             root.TryGetProperty("yawDeg", out var yawProp))
                    {
                        var sample = new VehicleTelemetrySample(
                            VehicleProfileId: root.TryGetProperty("vehicleProfileId", out var vp) ? vp.GetString() ?? "" : "",
                            X: xProp.GetDouble(),
                            Y: yProp.GetDouble(),
                            Z: zProp.GetDouble(),
                            YawDeg: yawProp.GetDouble(),
                            Speed: root.TryGetProperty("speed", out var sp) ? sp.GetDouble() : 0.0);
                        vehFrames.Add(sample);
                    }

                    if (stopCondition(actFrames, vehFrames))
                        break;
                }
            }
            catch (OperationCanceledException)
            {
                // Timeout reached; caller asserts on collected frames.
            }

            return (actFrames, vehFrames);
        }

        public async Task<int> ShutdownGracefullyAsync()
        {
            if (!RuntimeProcess.HasExited)
            {
                try { RuntimeProcess.StandardInput.Close(); } catch { }
                bool exited = await Task.Run(() => RuntimeProcess.WaitForExit(10_000));
                if (!exited)
                {
                    RuntimeProcess.Kill(entireProcessTree: true);
                    RuntimeProcess.WaitForExit(3_000);
                }
            }
            return RuntimeProcess.ExitCode;
        }

        public async ValueTask DisposeAsync()
        {
            try { await ShutdownGracefullyAsync(); } catch { }
            try { RuntimeProcess.Dispose(); } catch { }
            try
            {
                if (Directory.Exists(TempWorkDir))
                    Directory.Delete(TempWorkDir, recursive: true);
            }
            catch { }
        }
    }

    [Fact]
    public async Task Mavera_RealMultiProcessChain_RuntimeHydRustAndGateway_ExecutesFullClosedLoopAndShutsDownCleanly()
    {
        string repoRoot = FindRepoRoot();
        string hydRustExe = ResolveHydRustHostBinary(repoRoot);
        string gatewayDll = Path.Combine(repoRoot, "src", "HydronomOps.Gateway", "bin", "Release", "net8.0", "HydronomOps.Gateway.dll");
        Assert.True(File.Exists(gatewayDll), "HydronomOps.Gateway.dll (Release) must be built first.");

        await using var rt = await LiveRuntimeProcessHarness.LaunchAsync(
            repoRoot, hydRustExe, "hydronom_usv_mavera_2026", twinMode: "Shadow");

        int gatewayPort = AllocateFreeLoopbackPort();
        var gwErr = new StringBuilder();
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
        gwPsi.ArgumentList.Add("--RuntimeTcp:Host=127.0.0.1");
        gwPsi.ArgumentList.Add($"--RuntimeTcp:Port={rt.TelemetryPort}");
        gwPsi.ArgumentList.Add("--RuntimeTcp:ReconnectDelayMs=150");
        gwPsi.Environment["HYDRONOM_STOP_ON_STDIN_EOF"] = "1";

        using var gatewayProc = Process.Start(gwPsi)!;
        gatewayProc.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (gwErr) gwErr.AppendLine(e.Data); };
        gatewayProc.BeginOutputReadLine();
        gatewayProc.BeginErrorReadLine();

        int? observedHydRustPid = null;
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{gatewayPort}"), Timeout = TimeSpan.FromSeconds(3) };

            // Wait for Gateway process to connect to real Runtime process
            bool gwConnected = false;
            for (int i = 0; i < 60; i++)
            {
                if (gatewayProc.HasExited)
                    Assert.Fail($"Gateway exited early (code={gatewayProc.ExitCode}): {gwErr}");
                try
                {
                    var resp = await http.GetAsync("/api/v1/runtime/status");
                    if (resp.IsSuccessStatusCode)
                    {
                        var parsed = JsonSerializer.Deserialize<RuntimeStatusV1>(
                            await resp.Content.ReadAsStringAsync(),
                            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                        if (parsed is { RuntimeConnected: true, ReceivedMessages: > 0 })
                        {
                            gwConnected = true;
                            break;
                        }
                    }
                }
                catch { }
                await Task.Delay(120);
            }
            Assert.True(gwConnected, "Gateway process did not connect to Runtime process.");

            // Command real mission over TCP CommandServer: Arm + GoToPoint(5.0, 0.0, 0.0)
            string armAck = await rt.SendCommandAsync("{\"type\":\"Arm\"}");
            Assert.Contains("\"ok\":true", armAck, StringComparison.OrdinalIgnoreCase);

            string goAck = await rt.SendCommandAsync("{\"type\":\"GoToPoint\",\"target\":{\"x\":5.0,\"y\":0.0,\"z\":0.0}}");
            Assert.Contains("\"ok\":true", goAck, StringComparison.OrdinalIgnoreCase);

            // Observe full closed loop across real Runtime -> HR/2 -> hydrust-host -> virtual physics -> simulated sensors -> telemetry
            var (actFrames, vehFrames) = await rt.CollectTelemetryUntilAsync(
                (acts, vehs) => acts.Any(a => a.HydRustCommandCount >= 5 && a.ForceX > 0.1) &&
                                vehs.Any(v => v.X >= 1.2),
                TimeSpan.FromSeconds(15));

            Assert.NotEmpty(actFrames);
            Assert.NotEmpty(vehFrames);

            var activeFrame = actFrames.Last();
            observedHydRustPid = activeFrame.HydRustPid;

            Assert.True(activeFrame.HydRustEnabled);
            Assert.NotNull(observedHydRustPid);
            Assert.True(observedHydRustPid!.Value > 0 && observedHydRustPid.Value != rt.RuntimeProcess.Id,
                $"hydrust-host must run as a separate OS process (runtimePid={rt.RuntimeProcess.Id}, hydRustPid={observedHydRustPid}).");
            Assert.True(activeFrame.HydRustRunning);
            Assert.False(activeFrame.HydRustFaultLatched);
            Assert.False(activeFrame.HydRustNeutralized);
            Assert.True(activeFrame.HydRustCommandCount >= 5, $"Expected >=5 HR/2 commands, got {activeFrame.HydRustCommandCount}");
            Assert.Equal(0L, activeFrame.CSharpAllocatorCallCount); // C# allocator NEVER invoked!
            Assert.Equal((byte)1, activeFrame.OutputDomainCode);    // VirtualSimulation ONLY!
            Assert.Equal((byte)2, activeFrame.ChannelCount);        // Mavera twin thrusters
            Assert.Equal(0L, activeFrame.DecisionTruthReadCount);   // EstimatedOnly, zero truth reads!
            Assert.Contains(actFrames, f => f.ForceX > 0.1);
            Assert.True(vehFrames.Max(v => v.X) >= 1.2, $"Mavera did not advance in virtual physics; maxX={vehFrames.Max(v => v.X):F3}");

            // Confirm Gateway /snapshot also reflects simulated progress
            var snapRaw = await http.GetStringAsync("/snapshot");
            Assert.Contains("\"isSimulated\":true", snapRaw, StringComparison.OrdinalIgnoreCase);

            // Clean mission stop + shutdown
            await rt.SendCommandAsync("{\"type\":\"Stop\"}");
            await rt.SendCommandAsync("{\"type\":\"Disarm\"}");

            int rtExit = await rt.ShutdownGracefullyAsync();
            Assert.Equal(0, rtExit);

            // Verify child hydrust-host OS process exited cleanly with zero orphan leak!
            bool childStillAlive = false;
            try
            {
                using var child = Process.GetProcessById(observedHydRustPid.Value);
                childStillAlive = !child.WaitForExit(3_000);
            }
            catch (ArgumentException)
            {
                childStillAlive = false; // Already exited cleanly.
            }
            Assert.False(childStillAlive, $"Orphan hydrust-host PID {observedHydRustPid} remained alive after Runtime shutdown!");

            _output.WriteLine(
                $"Mavera 3-process chain PASS: runtimePid={rt.RuntimeProcess.Id}, hydRustPid={observedHydRustPid}, gwPid={gatewayProc.Id}, hrCmds={activeFrame.HydRustCommandCount}, maxX={vehFrames.Max(v => v.X):F2}m, stepNs={activeFrame.StepElapsedNs}");
        }
        finally
        {
            if (!gatewayProc.HasExited)
            {
                try { gatewayProc.StandardInput.Close(); } catch { }
                if (!gatewayProc.WaitForExit(5_000))
                {
                    gatewayProc.Kill(entireProcessTree: true);
                    gatewayProc.WaitForExit(2_000);
                }
            }
        }
        Assert.Equal(0, gatewayProc.ExitCode);
    }

    [Fact]
    public async Task Mavera_RealProcessFaults_HostKillFailsClosed_InvalidCommandRejected_AndTimeoutLatchesFault()
    {
        string repoRoot = FindRepoRoot();
        string hydRustExe = ResolveHydRustHostBinary(repoRoot);

        // --- PART A: Live OS-kill of hydrust-host mid-mission -> Runtime MUST fail closed with zero C# fallback ---
        await using (var rt = await LiveRuntimeProcessHarness.LaunchAsync(repoRoot, hydRustExe, "hydronom_usv_mavera_2026"))
        {
            Assert.Contains("\"ok\":true", await rt.SendCommandAsync("{\"type\":\"Arm\"}"), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\"ok\":true", await rt.SendCommandAsync("{\"type\":\"GoToPoint\",\"target\":{\"x\":15.0,\"y\":0.0,\"z\":0.0}}"), StringComparison.OrdinalIgnoreCase);

            var (preKill, _) = await rt.CollectTelemetryUntilAsync(
                (acts, _) => acts.Any(a => a.HydRustCommandCount >= 3 && a.HydRustPid is > 0 && a.ForceX > 0.1),
                TimeSpan.FromSeconds(10));

            int hydRustPid = preKill.Last(a => a.HydRustPid is > 0).HydRustPid!.Value;
            Assert.True(preKill.Last().HydRustRunning);
            Assert.Equal(0L, preKill.Last().CSharpAllocatorCallCount);

            // Real OS-level kill of separate hydrust-host process!
            using (var victim = Process.GetProcessById(hydRustPid))
            {
                victim.Kill(entireProcessTree: true);
                victim.WaitForExit(3_000);
            }

            // Runtime process stays alive, latches fault, outputs strictly ZERO wrench, and NEVER falls back to C# allocator!
            var (postKill, _) = await rt.CollectTelemetryUntilAsync(
                (acts, _) => acts.Any(a => a.HydRustFaultLatched && !a.HydRustRunning),
                TimeSpan.FromSeconds(10));

            Assert.Contains(postKill, a => a.HydRustFaultLatched && !a.HydRustRunning);
            var faultFrame = postKill.Last(a => a.HydRustFaultLatched);
            Assert.Equal(0L, faultFrame.CSharpAllocatorCallCount);
            Assert.Equal(0.0, faultFrame.ForceX, 9);
            Assert.Equal(0.0, faultFrame.ForceY, 9);
            Assert.Equal(0.0, faultFrame.ForceZ, 9);
            Assert.Equal(0.0, faultFrame.TorqueZ, 9);

            // --- PART B1: Invalid JSON & unknown/non-finite TCP commands rejected cleanly across process boundary ---
            string badJsonAck = await rt.SendCommandAsync("{not-valid-json");
            Assert.Contains("\"ok\":false", badJsonAck, StringComparison.OrdinalIgnoreCase);

            string unknownCmdAck = await rt.SendCommandAsync("{\"type\":\"DirectPwmOverride\",\"pwm\":2000}");
            Assert.Contains("\"ok\":false", unknownCmdAck, StringComparison.OrdinalIgnoreCase);

            string nanTargetAck = await rt.SendCommandAsync("{\"type\":\"GoToPoint\",\"target\":{\"x\":null}}");
            Assert.Contains("\"ok\":false", nanTargetAck, StringComparison.OrdinalIgnoreCase);

            Assert.Equal(0, await rt.ShutdownGracefullyAsync());
        }

        // --- PART B2: Real binary HR/2 protocol rejections against real hydrust-host process ---
        var profilesRoot = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
        var mavera = new VehicleProfileJsonLoader()
            .LoadProfilesFromRoot(profilesRoot, failOnInvalid: true)
            .Single(p => p.Identity.ProfileId == "hydronom_usv_mavera_2026");
        var twin = VehicleProfileViewProjector.ProjectDigitalTwinView(mavera);
        byte[] digest = Convert.FromHexString(twin.ProfileDigest);
        string wireId = HydRustHostProcessExecutor.ToWireVehicleId(twin.VehicleId);

        using (var armedHost = HydRustHostProcessExecutor.Start(hydRustExe, wireId, digest, twin.LogicalThrusters, localVirtualArm: true))
        {
            var hs = armedHost.PerformHandshake(wireId, "hydrust-neg-01", digest, sessionId: 9001, sessionEpoch: 1);
            Assert.True(hs.Accepted);

            // Wrong session_id MUST neutralize (zero wrench, safe_neutral=true)
            var wrongSession = armedHost.SendMotionTargetOrFailClosed(new HydroLinkMotionTargetV2(
                CommandId: 1, ReplacesCommandId: 0, SessionId: 9999, SessionEpoch: 1,
                Semantic: MotionTargetSemantic.BodyWrench, ReferenceFrame: HydroLinkFrameMask.BaseLink,
                AxesMask: MotionAxisMask.Surge | MotionAxisMask.Yaw, LeaseMs: 500,
                Surge: 20.0, Sway: 0, Heave: 0, Roll: 0, Pitch: 0, Yaw: 5.0));
            Assert.True(wrongSession.Neutralized);
            Assert.Equal(Vec3.Zero, wrongSession.AchievedForceBody);

            // Invalid zero-lease target MUST be rejected & neutralized
            var zeroLease = armedHost.SendMotionTargetOrFailClosed(new HydroLinkMotionTargetV2(
                CommandId: 2, ReplacesCommandId: 1, SessionId: 9001, SessionEpoch: 1,
                Semantic: MotionTargetSemantic.BodyWrench, ReferenceFrame: HydroLinkFrameMask.BaseLink,
                AxesMask: MotionAxisMask.Surge, LeaseMs: 0,
                Surge: 20.0, Sway: 0, Heave: 0, Roll: 0, Pitch: 0, Yaw: 0));
            Assert.False(zeroLease.Succeeded);
            Assert.True(zeroLease.Neutralized);
            Assert.Equal(Vec3.Zero, zeroLease.AchievedForceBody);

            // Non-finite NaN wrench MUST be rejected & neutralized
            var nanWrench = armedHost.SendMotionTargetOrFailClosed(new HydroLinkMotionTargetV2(
                CommandId: 3, ReplacesCommandId: 2, SessionId: 9001, SessionEpoch: 1,
                Semantic: MotionTargetSemantic.BodyWrench, ReferenceFrame: HydroLinkFrameMask.BaseLink,
                AxesMask: MotionAxisMask.Surge, LeaseMs: 500,
                Surge: double.NaN, Sway: 0, Heave: 0, Roll: 0, Pitch: 0, Yaw: 0));
            Assert.False(nanWrench.Succeeded);
            Assert.True(nanWrench.Neutralized);

            Assert.Equal(0, armedHost.ShutdownCleanly());
        }

        // Unarmed hydrust-host (localVirtualArm: false) MUST veto and neutralize any remote motion target!
        using (var unarmedHost = HydRustHostProcessExecutor.Start(hydRustExe, wireId, digest, twin.LogicalThrusters, localVirtualArm: false))
        {
            var hs = unarmedHost.PerformHandshake(wireId, "hydrust-neg-02", digest, sessionId: 9002, sessionEpoch: 1);
            Assert.True(hs.Accepted);
            var vetoed = unarmedHost.ExecuteBodyWrenchOrFailClosed(1, new Vec3(20, 0, 0), Vec3.Zero);
            Assert.True(vetoed.Neutralized);
            Assert.Equal(Vec3.Zero, vetoed.AchievedForceBody);
            Assert.Equal(0, unarmedHost.ShutdownCleanly());
        }

        // --- PART C: Real read timeout against a stalled separate OS process -> latches HYDRUST_HOST_READ_TIMEOUT ---
        string? tempStallDir = null;
        try
        {
            string stallPath;
            if (OperatingSystem.IsWindows())
            {
                // cmd.exe executes directly via CreateProcess (UseShellExecute=false), ignores unknown flags,
                // emits no valid HR/2 frames, and waits on stdin until readTimeoutMs expires.
                stallPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            }
            else
            {
                tempStallDir = Path.Combine(Path.GetTempPath(), $"hydrust_stall_{Guid.NewGuid():N}");
                Directory.CreateDirectory(tempStallDir);
                stallPath = Path.Combine(tempStallDir, "stalling_host.sh");
                File.WriteAllText(stallPath, "#!/bin/sh\nsleep 30\n");
                File.SetUnixFileMode(stallPath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            Assert.True(File.Exists(stallPath), $"Stalling process executable not found: {stallPath}");

            var sw = Stopwatch.StartNew();
            using var stalled = HydRustHostProcessExecutor.Start(
                stallPath, wireId, digest, twin.LogicalThrusters, localVirtualArm: true, readTimeoutMs: 250);
            var hs = stalled.PerformHandshake(wireId, "hydrust-timeout", digest, sessionId: 9003, sessionEpoch: 1);
            sw.Stop();

            Assert.False(hs.Accepted);
            Assert.True(stalled.FaultLatched);
            Assert.Equal("HYDRUST_HOST_READ_TIMEOUT", stalled.LastFaultReason);
            Assert.True(sw.ElapsedMilliseconds < 4_000, $"Timeout took too long: {sw.ElapsedMilliseconds} ms");

            var afterTimeout = stalled.ExecuteBodyWrenchOrFailClosed(1, new Vec3(15, 0, 0), Vec3.Zero);
            Assert.False(afterTimeout.Succeeded);
            Assert.True(afterTimeout.FaultLatched);
            Assert.False(afterTimeout.FallbackToCSharpAttempted);
            Assert.Equal(Vec3.Zero, afterTimeout.AchievedForceBody);
        }
        finally
        {
            if (tempStallDir is not null)
            {
                try { Directory.Delete(tempStallDir, recursive: true); } catch { }
            }
        }
    }

    [Fact]
    public async Task Mavera_RealProcess_OffShadowPredictive_CausalDecisionComparisonOverHydRust()
    {
        string repoRoot = FindRepoRoot();
        string hydRustExe = ResolveHydRustHostBinary(repoRoot);

        async Task<(List<TelemetryObservation> Acts, List<VehicleTelemetrySample> Vehs)> RunModeAsync(string twinMode)
        {
            await using var rt = await LiveRuntimeProcessHarness.LaunchAsync(
                repoRoot, hydRustExe, "hydronom_usv_mavera_2026",
                twinMode: twinMode, silEnergyWh: 10.03, tickMs: 40);

            Assert.Contains("\"ok\":true", await rt.SendCommandAsync("{\"type\":\"Arm\"}"), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\"ok\":true", await rt.SendCommandAsync("{\"type\":\"HeadingHold\",\"target\":{\"x\":0.0,\"y\":30.0,\"z\":0.0}}"), StringComparison.OrdinalIgnoreCase);

            var result = await rt.CollectTelemetryUntilAsync(
                (acts, vehs) => twinMode == "PredictiveAdvisory"
                    ? acts.Any(a => a.SilProposalChanged && a.ConsumedIntentReason == "SIL_ENERGY_RESERVE") && acts.Count >= 6
                    : acts.Any(a => a.HydRustCommandCount >= 6 && Math.Abs(a.TorqueZ) > 0.05) && vehs.Any(v => Math.Abs(v.YawDeg) > 1.0),
                TimeSpan.FromSeconds(12));

            Assert.Equal(0, await rt.ShutdownGracefullyAsync());
            return result;
        }

        var off = await RunModeAsync("Disabled");
        var shadow = await RunModeAsync("Shadow");
        var predictive = await RunModeAsync("PredictiveAdvisory");

        // All three runs executed through real separate hydrust-host OS processes with zero C# allocator calls & zero truth reads!
        foreach (var run in new[] { off, shadow, predictive })
        {
            Assert.NotEmpty(run.Acts);
            Assert.All(run.Acts, a =>
            {
                Assert.True(a.HydRustEnabled);
                Assert.Equal(0L, a.CSharpAllocatorCallCount);
                Assert.Equal(0L, a.DecisionTruthReadCount);
            });
        }

        // OFF and Shadow MUST both have ZERO causal override and produce non-zero HydRust drive torque + yaw motion
        Assert.DoesNotContain(off.Acts, a => a.SilProposalChanged);
        Assert.DoesNotContain(off.Acts, a => a.ConsumedIntentReason == "SIL_ENERGY_RESERVE");
        Assert.Contains(off.Acts, a => a.HydRustCommandCount > 0 && Math.Abs(a.TorqueZ) > 0.05);
        Assert.True(off.Vehs.Max(v => Math.Abs(v.YawDeg)) > 1.0, "OFF mode must rotate toward heading target.");

        Assert.DoesNotContain(shadow.Acts, a => a.SilProposalChanged);
        Assert.DoesNotContain(shadow.Acts, a => a.ConsumedIntentReason == "SIL_ENERGY_RESERVE");
        Assert.Contains(shadow.Acts, a => a.HydRustCommandCount > 0 && Math.Abs(a.TorqueZ) > 0.05);
        Assert.True(shadow.Vehs.Max(v => Math.Abs(v.YawDeg)) > 1.0, "Shadow mode must match OFF behavior with zero causal impact.");

        // PredictiveAdvisory under low energy (10.03 Wh) MUST causally switch intent to HoldPosition (SIL_ENERGY_RESERVE)!
        Assert.Contains(predictive.Acts, a =>
            a.SilProposalChanged &&
            a.SilProposalReason.Contains("InfeasibleEnergyReserve", StringComparison.OrdinalIgnoreCase) &&
            a.ConsumedIntentReason == "SIL_ENERGY_RESERVE" &&
            a.ConsumedIntentKind == "HoldPosition");

        double offPeakTorque = off.Acts.Max(a => Math.Abs(a.TorqueZ));
        double predFinalTorque = Math.Abs(predictive.Acts.Last().TorqueZ);
        Assert.True(predFinalTorque < offPeakTorque,
            $"Predictive SIL_ENERGY_RESERVE must suppress drive torque vs OFF (offPeak={offPeakTorque:F3} Nm, predFinal={predFinalTorque:F3} Nm).");

        _output.WriteLine(
            $"Mavera real-process OFF/Shadow/Predictive PASS: offPeakTz={offPeakTorque:F2}Nm, shadowPeakTz={shadow.Acts.Max(a => Math.Abs(a.TorqueZ)):F2}Nm, predFinalTz={predFinalTorque:F2}Nm, predReason={predictive.Acts.Last(a => a.SilProposalChanged).ConsumedIntentReason}");
    }

    [Theory]
    [InlineData("hydronom_usv_mavera_2026", "GoToPoint", 5.0, 0.0, 0.0, 2, true)]
    [InlineData("hydronom_uuv_main_2026", "HeadingHold", 0.0, 30.0, -1.0, 6, true)]
    [InlineData("hydronom_ugv_arazi_ref", "GoToPoint", 5.0, 0.0, 0.0, 4, true)]
    [InlineData("hydronom_vtol_demirag_2026", "GoToPoint", 5.0, 0.0, 0.0, 5, true)]
    [InlineData("hydronom_sailboat_yelkin_2026", "HeadingHold", 0.0, 30.0, 0.0, 2, false)]
    public async Task AllFiveVehicleFamilies_RealMultiProcess_RuntimeAndHydRustHost_ExecuteClosedLoopCleanly(
        string profileId,
        string commandType,
        double tx,
        double ty,
        double tz,
        byte expectedChannels,
        bool hasMotorThrusters)
    {
        string repoRoot = FindRepoRoot();
        string hydRustExe = ResolveHydRustHostBinary(repoRoot);

        await using var rt = await LiveRuntimeProcessHarness.LaunchAsync(
            repoRoot,
            hydRustExe,
            profileId,
            twinMode: "Shadow",
            windNorthMps: hasMotorThrusters ? null : -3.0,
            tickMs: 40);

        Assert.Contains("\"ok\":true", await rt.SendCommandAsync("{\"type\":\"Arm\"}"), StringComparison.OrdinalIgnoreCase);
        string missionCmd = string.Format(
            System.Globalization.CultureInfo.InvariantCulture,
            "{{\"type\":\"{0}\",\"target\":{{\"x\":{1:R},\"y\":{2:R},\"z\":{3:R}}}}}",
            commandType, tx, ty, tz);
        Assert.Contains("\"ok\":true", await rt.SendCommandAsync(missionCmd), StringComparison.OrdinalIgnoreCase);

        var (actFrames, vehFrames) = await rt.CollectTelemetryUntilAsync(
            (acts, vehs) => acts.Any(a => a.HydRustCommandCount >= 4) &&
                            (hasMotorThrusters
                                ? (commandType == "HeadingHold"
                                    ? vehs.Any(v => Math.Abs(v.YawDeg) > 0.5)
                                    : vehs.Any(v => Math.Abs(v.X) > 0.25 || Math.Abs(v.Y) > 0.25))
                                : vehs.Any(v => Math.Abs(v.Y) > 0.05 || Math.Abs(v.YawDeg) > 0.5)),
            TimeSpan.FromSeconds(15));

        Assert.NotEmpty(actFrames);
        Assert.NotEmpty(vehFrames);

        var lastAct = actFrames.Last();
        Assert.True(lastAct.HydRustEnabled);
        Assert.NotNull(lastAct.HydRustPid);
        Assert.NotEqual(rt.RuntimeProcess.Id, lastAct.HydRustPid!.Value);
        Assert.True(lastAct.HydRustRunning);
        Assert.False(lastAct.HydRustFaultLatched);
        Assert.False(lastAct.HydRustNeutralized);
        Assert.True(lastAct.HydRustCommandCount >= 4, $"{profileId}: expected >=4 HR/2 commands, got {lastAct.HydRustCommandCount}");
        Assert.Equal(0L, lastAct.CSharpAllocatorCallCount);
        Assert.Equal((byte)1, lastAct.OutputDomainCode); // VirtualSimulation ONLY!
        Assert.Equal(expectedChannels, lastAct.ChannelCount);
        Assert.Equal(0L, lastAct.DecisionTruthReadCount);

        Assert.All(vehFrames, v => Assert.Equal(profileId, v.VehicleProfileId));

        if (hasMotorThrusters)
        {
            Assert.Contains(actFrames, a => Math.Abs(a.ForceX) > 0.05 || Math.Abs(a.ForceY) > 0.05 || Math.Abs(a.TorqueZ) > 0.05);
            if (commandType == "HeadingHold")
            {
                double maxYaw = vehFrames.Max(v => Math.Abs(v.YawDeg));
                Assert.True(maxYaw > 0.5, $"{profileId}: expected yaw response > 0.5 deg, got {maxYaw:F3} deg");
            }
            else
            {
                double maxDisp = vehFrames.Max(v => Math.Sqrt(v.X * v.X + v.Y * v.Y));
                Assert.True(maxDisp > 0.25, $"{profileId}: expected physical displacement > 0.25m, got {maxDisp:F3}m");
            }
        }
        else
        {
            // Yelkin Sailboat Y01 law: HydRust MUST enforce strictly 0.0 N motor thrust; motion comes strictly from wind + virtual rudder!
            Assert.All(actFrames, a =>
            {
                Assert.Equal(0.0, a.ForceX, 9);
                Assert.Equal(0.0, a.ForceY, 9);
                Assert.Equal(0.0, a.ForceZ, 9);
            });
            double maxYaw = vehFrames.Max(v => Math.Abs(v.YawDeg));
            double maxWindDrift = vehFrames.Max(v => Math.Sqrt(v.X * v.X + v.Y * v.Y));
            Assert.True(maxYaw > 0.5 || maxWindDrift > 0.05,
                $"{profileId}: sailboat did not respond to wind + HydRust-authorized rudder (maxYaw={maxYaw:F2}deg, maxDisp={maxWindDrift:F3}m).");
        }

        int exitCode = await rt.ShutdownGracefullyAsync();
        Assert.Equal(0, exitCode);

        _output.WriteLine(
            $"{profileId} multi-process PASS: rtPid={rt.RuntimeProcess.Id}, hrPid={lastAct.HydRustPid}, ch={lastAct.ChannelCount}, cmds={lastAct.HydRustCommandCount}, maxX={vehFrames.Max(v => Math.Abs(v.X)):F2}m, maxY={vehFrames.Max(v => Math.Abs(v.Y)):F2}m, maxYaw={vehFrames.Max(v => Math.Abs(v.YawDeg)):F2}deg");
    }
}
