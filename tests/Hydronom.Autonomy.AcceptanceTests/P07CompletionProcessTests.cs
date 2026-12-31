using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Hydronom.Contracts;
using HydronomOps.Gateway.Endpoints;
using HydronomOps.Gateway.Security;
using Xunit;

namespace Hydronom.Autonomy.AcceptanceTests;

/// <summary>
/// P07 completion: real Runtime/Gateway processes keep authentication enabled.
/// Harnesses sign commands; unsigned process commands stay rejected.
/// </summary>
[Collection("RuntimeAutonomyHost")]
public sealed class P07CompletionProcessTests
{
    [Fact]
    public async Task RealRuntimeProcess_RejectsUnsignedArm_AndAcceptsAuthenticatedArm()
    {
        string repoRoot = FindRepoRoot();
        string runtimeBin = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "bin", "Release", "net8.0");
        Assert.True(File.Exists(Path.Combine(runtimeBin, "Hydronom.Runtime.dll")));

        int cmdPort = AllocateFreeLoopbackPort();
        int telPort = AllocateFreeLoopbackPort();
        string tempWork = Path.Combine(Path.GetTempPath(), "hydronom_p07_auth_" + Guid.NewGuid().ToString("N"));
        CopyDirectory(runtimeBin, tempWork);

        const string vehicleId = "hydronom-surface-mk1";
        WriteRuntimeOverlay(tempWork, repoRoot, cmdPort, telPort, vehicleId, signedBridgePort: null);

        string commandKey = CommandServerAuthenticatedEnvelope.CreateEphemeralTestKey();
        Process? runtimeProc = null;
        try
        {
            runtimeProc = StartRuntime(tempWork, commandKey, bridgeKey: null);
            await WaitForPortAsync(runtimeProc, cmdPort);

            string unsigned = await SendRawAsync(cmdPort, "{\"type\":\"Arm\"}");
            Assert.Contains("\"ok\":false", unsigned, StringComparison.OrdinalIgnoreCase);

            string signed = CommandServerAuthenticatedEnvelope.SignJson(
                "{\"type\":\"Arm\"}",
                vehicleId,
                CommandServerAuthenticatedEnvelope.ResolveKeyBytes(commandKey));
            string ack = await SendRawAsync(cmdPort, signed);
            Assert.Contains("\"ok\":true", ack, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            StopProcess(runtimeProc);
            TryDelete(tempWork);
        }
    }

    [Fact]
    public async Task RealGatewayAndRuntimeProcesses_DeliverAuthenticatedArmThroughSignedBridge()
    {
        string repoRoot = FindRepoRoot();
        string runtimeBin = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "bin", "Release", "net8.0");
        string gatewayDll = Path.Combine(repoRoot, "src", "HydronomOps.Gateway", "bin", "Release", "net8.0", "HydronomOps.Gateway.dll");
        Assert.True(File.Exists(Path.Combine(runtimeBin, "Hydronom.Runtime.dll")));
        Assert.True(File.Exists(gatewayDll));

        int cmdPort = AllocateFreeLoopbackPort();
        int telPort = AllocateFreeLoopbackPort();
        int bridgePort = AllocateFreeLoopbackPort();
        int gatewayPort = AllocateFreeLoopbackPort();
        string tempWork = Path.Combine(Path.GetTempPath(), "hydronom_p07_bridge_" + Guid.NewGuid().ToString("N"));
        CopyDirectory(runtimeBin, tempWork);

        const string vehicleId = "hydronom-surface-mk1";
        WriteRuntimeOverlay(tempWork, repoRoot, cmdPort, telPort, vehicleId, bridgePort);

        string commandKey = CommandServerAuthenticatedEnvelope.CreateEphemeralTestKey();
        string bridgeKey = CommandServerAuthenticatedEnvelope.CreateEphemeralTestKey();
        string gatewaySigningKey = CommandServerAuthenticatedEnvelope.CreateEphemeralTestKey();

        Process? runtimeProc = null;
        Process? gatewayProc = null;
        try
        {
            runtimeProc = StartRuntime(tempWork, commandKey, bridgeKey);
            await WaitForPortAsync(runtimeProc, cmdPort);
            await WaitForPortAsync(runtimeProc, bridgePort);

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
            gwPsi.ArgumentList.Add($"--RuntimeTcp:Port={telPort}");
            gwPsi.ArgumentList.Add("--RuntimeCommandBridge:Enabled=true");
            gwPsi.ArgumentList.Add("--RuntimeCommandBridge:DefaultHost=127.0.0.1");
            gwPsi.ArgumentList.Add($"--RuntimeCommandBridge:DefaultPort={bridgePort}");
            gwPsi.Environment["HYDRONOM_STOP_ON_STDIN_EOF"] = "1";
            gwPsi.Environment["HYDRONOM_COMMAND_BRIDGE_HMAC_KEY"] = bridgeKey;
            gwPsi.Environment[GatewayAuthOptions.DefaultSigningKeyEnvVar] = gatewaySigningKey;

            gatewayProc = Process.Start(gwPsi)!;
            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{gatewayPort}"), Timeout = TimeSpan.FromSeconds(3) };

            bool ready = false;
            for (int i = 0; i < 60; i++)
            {
                if (gatewayProc.HasExited)
                    Assert.Fail("Gateway exited before command delivery.");
                try
                {
                    var status = await http.GetAsync("/api/v1/runtime/status");
                    if (status.IsSuccessStatusCode)
                    {
                        ready = true;
                        break;
                    }
                }
                catch { }
                await Task.Delay(150);
            }
            Assert.True(ready, "Gateway HTTP endpoint did not become ready.");

            var now = DateTimeOffset.UtcNow;
            var command = new OperatorCommandV1
            {
                SchemaVersion = OperatorCommandV1.Version,
                SchemaId = OperatorCommandV1.SchemaIdValue,
                CommandId = $"cmd-{Guid.NewGuid():N}",
                CorrelationId = $"corr-{Guid.NewGuid():N}",
                VehicleId = vehicleId,
                IssuerId = "p07-operator",
                IssuerRole = "Operator",
                Kind = OperatorCommandKindV1.Arm,
                ClockDomain = ClockDomainV1.RealUtc,
                IssuedUtc = now,
                ExpiresUtc = now.AddMinutes(2),
                RealWallClockUtc = now
            };

            string token = GatewayTokenCodec.IssueToken(
                "p07-operator",
                GatewayOperatorRole.Operator,
                DateTime.UtcNow.AddMinutes(-1),
                DateTime.UtcNow.AddMinutes(10),
                Encoding.UTF8.GetBytes(gatewaySigningKey));

            using var req = new HttpRequestMessage(HttpMethod.Post, GatewayCommandEndpointExtensions.CommandsPath);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Content = new StringContent(JsonSerializer.Serialize(command, HydronomContractJson.DefaultOptions), Encoding.UTF8, "application/json");
            using var resp = await http.SendAsync(req);
            string body = await resp.Content.ReadAsStringAsync();
            Assert.True(resp.IsSuccessStatusCode, $"Gateway command delivery failed: {(int)resp.StatusCode} {body}");

            var ack = JsonSerializer.Deserialize<CommandAckV1>(body, HydronomContractJson.DefaultOptions);
            Assert.NotNull(ack);
            Assert.True(ack!.Accepted, $"Runtime ACK was not accepted: {ack.Status} {ack.ReasonCode}");
            Assert.NotEqual(CommandAckStatusV1.RuntimeUnavailable, ack.Status);
            Assert.False(ack.ActuationAuthorityGranted);
        }
        finally
        {
            StopProcess(gatewayProc);
            StopProcess(runtimeProc);
            TryDelete(tempWork);
        }
    }

    private static Process StartRuntime(string workDir, string commandKey, string? bridgeKey)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = workDir,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("Hydronom.Runtime.dll");
        psi.Environment["HYDRONOM_STOP_ON_STDIN_EOF"] = "1";
        psi.Environment[CommandServerOptions.DefaultHmacKeyEnvVar] = commandKey;
        if (!string.IsNullOrWhiteSpace(bridgeKey))
            psi.Environment["HYDRONOM_COMMAND_BRIDGE_HMAC_KEY"] = bridgeKey;
        var proc = Process.Start(psi)!;
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        return proc;
    }

    private static void WriteRuntimeOverlay(string tempWork, string repoRoot, int cmdPort, int telPort, string vehicleId, int? signedBridgePort)
    {
        var overlay = new Dictionary<string, object?>
        {
            ["Simulation"] = new { Mode = "Sim", AllowExternalPoseOverride = false },
            ["SensorSource"] = new
            {
                Type = "TcpJson",
                PreferExternal = false,
                TcpJson = new { Host = "127.0.0.1", Port = telPort, FreshMs = 300 }
            },
            ["VehicleProfile"] = new
            {
                Enabled = true,
                ProfilesRoot = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles"),
                ProfileId = "hydronom_surface_mk1",
                VehicleId = vehicleId
            },
            ["ScenarioRuntime"] = new { Enabled = false },
            ["MotorController"] = new { Type = "Mock" },
            ["AI"] = new { Provider = "disabled" },
            ["Control"] = new Dictionary<string, object?>
            {
                ["CommandServer"] = new { Host = "127.0.0.1", Port = cmdPort },
                ["SignedBridge"] = signedBridgePort is int port
                    ? new { Enabled = true, Host = "127.0.0.1", Port = port }
                    : new { Enabled = false }
            },
            ["Runtime"] = new
            {
                TickMs = 20,
                UseSyntheticStateWhenNoExternal = true,
                Cognition = new { Enabled = false },
                TelemetrySummary = new { Enabled = true, VehicleId = vehicleId, Every = 1, EnableDefaultSimSensors = true }
            }
        };
        Directory.CreateDirectory(Path.Combine(tempWork, "Configs"));
        File.WriteAllText(Path.Combine(tempWork, "Configs", "zz-p07-completion.json"), JsonSerializer.Serialize(overlay), Encoding.UTF8);
    }

    private static async Task<string> SendRawAsync(int port, string jsonLine)
    {
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", port);
        using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        _ = await reader.ReadLineAsync();
        await writer.WriteLineAsync(jsonLine);
        return await reader.ReadLineAsync() ?? string.Empty;
    }

    private static async Task WaitForPortAsync(Process proc, int port)
    {
        for (int i = 0; i < 80; i++)
        {
            if (proc.HasExited)
                Assert.Fail($"Process exited early with code {proc.ExitCode}.");
            try
            {
                using var probe = new TcpClient();
                await probe.ConnectAsync("127.0.0.1", port);
                return;
            }
            catch (SocketException)
            {
                await Task.Delay(75);
            }
        }
        Assert.Fail($"Port {port} did not open.");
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

    private static void CopyDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (string file in Directory.GetFiles(sourceDir))
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: true);
        foreach (string sub in Directory.GetDirectories(sourceDir))
            CopyDirectory(sub, Path.Combine(destDir, Path.GetFileName(sub)));
    }

    private static void StopProcess(Process? proc)
    {
        if (proc is null) return;
        try { if (!proc.HasExited) { proc.Kill(true); proc.WaitForExit(2_000); } } catch { }
        proc.Dispose();
    }

    private static void TryDelete(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }
}
