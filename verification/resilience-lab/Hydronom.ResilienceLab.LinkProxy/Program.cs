using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hydronom.Contracts;

namespace Hydronom.ResilienceLab.LinkProxy;

internal sealed record ProxyRule(
    [property: JsonPropertyName("faultId")] string FaultId,
    [property: JsonPropertyName("domain")] string Domain,
    [property: JsonPropertyName("faultType")] string FaultType,
    [property: JsonPropertyName("startFrame")] int StartFrame,
    [property: JsonPropertyName("durationFrames")] int? DurationFrames,
    [property: JsonPropertyName("parameters")] Dictionary<string, double>? Parameters);

internal sealed record ProxyConfig(
    [property: JsonPropertyName("realHydRustHostPath")] string RealHydRustHostPath,
    [property: JsonPropertyName("eventLogPath")] string EventLogPath,
    [property: JsonPropertyName("seed")] int Seed,
    [property: JsonPropertyName("rules")] List<ProxyRule> Rules);

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static int Main(string[] args)
    {
        string? cfgPath = Environment.GetEnvironmentVariable("HYDRONOM_RL_PROXY_CONFIG");
        if (string.IsNullOrWhiteSpace(cfgPath) || !File.Exists(cfgPath))
        {
            Console.Error.WriteLine("[link-proxy] Missing HYDRONOM_RL_PROXY_CONFIG.");
            return 2;
        }

        ProxyConfig? cfg;
        try
        {
            cfg = JsonSerializer.Deserialize<ProxyConfig>(File.ReadAllText(cfgPath, Encoding.UTF8), JsonOpts);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[link-proxy] Failed to parse config: {ex.Message}");
            return 2;
        }

        if (cfg is null || string.IsNullOrWhiteSpace(cfg.RealHydRustHostPath) || !File.Exists(cfg.RealHydRustHostPath))
        {
            Console.Error.WriteLine($"[link-proxy] Real hydrust-host binary not found: {cfg?.RealHydRustHostPath}");
            return 3;
        }

        string? logDir = Path.GetDirectoryName(cfg.EventLogPath);
        if (!string.IsNullOrWhiteSpace(logDir))
            Directory.CreateDirectory(logDir);

        using var logWriter = new StreamWriter(cfg.EventLogPath, append: false, new UTF8Encoding(false)) { AutoFlush = true };
        void EmitEvent(string eventType, string? faultId, string? faultType, int frameIndex, string detail)
        {
            var entry = new
            {
                utc = DateTime.UtcNow.ToString("O"),
                eventType,
                faultId,
                faultType,
                frameIndex,
                detail
            };
            logWriter.WriteLine(JsonSerializer.Serialize(entry));
        }

        var psi = new ProcessStartInfo
        {
            FileName = cfg.RealHydRustHostPath,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (string arg in args)
            psi.ArgumentList.Add(arg);

        using var child = Process.Start(psi);
        if (child is null)
        {
            Console.Error.WriteLine("[link-proxy] Failed to spawn real hydrust-host.");
            return 4;
        }

        child.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
                Console.Error.WriteLine($"[hydrust-child] {e.Data}");
        };
        child.BeginErrorReadLine();

        EmitEvent("PROXY_STARTED", null, null, 0, $"proxyPid={Environment.ProcessId} childHydRustPid={child.Id} rules={cfg.Rules.Count}");

        try
        {
            using Stream rtIn = Console.OpenStandardInput();
            using Stream rtOut = Console.OpenStandardOutput();
            Stream hrIn = child.StandardInput.BaseStream;
            Stream hrOut = child.StandardOutput.BaseStream;

            var rtFramer = new HydroLinkBoundedStreamFramerV2();
            var hrFramer = new HydroLinkBoundedStreamFramerV2();
            var rtFrames = new List<HydroLinkDecodedFrameV2>();
            var hrFrames = new List<HydroLinkDecodedFrameV2>();

            byte[] readBuf = new byte[1024];
            byte[] hrReadBuf = new byte[1024];
            byte[] txBuf = new byte[HydroLinkHandshakeV2.MaxFrameBytes];

            int motionFrameIndex = 0;
            double[] laggedWrench = new double[6];
            bool hasLaggedState = false;

            while (true)
            {
                int n = rtIn.Read(readBuf, 0, readBuf.Length);
                if (n <= 0)
                {
                    EmitEvent("PROXY_EOF", null, null, motionFrameIndex, "Runtime closed stdin cleanly.");
                    break;
                }

                rtFramer.Feed(readBuf.AsSpan(0, n), rtFrames);

                while (rtFrames.Count > 0)
                {
                    var req = rtFrames[0];
                    rtFrames.RemoveAt(0);

                    if (req.Kind == HydroLinkV2Kind.MotionTarget)
                        motionFrameIndex++;

                    // Check pre-forward link/process faults on MotionTarget frames
                    if (req.Kind == HydroLinkV2Kind.MotionTarget)
                    {
                        var activeRules = GetActiveRules(cfg.Rules, motionFrameIndex);
                        bool terminateProxy = false;
                        bool dropReply = false;

                        foreach (var rule in activeRules)
                        {
                            string ft = rule.FaultType.ToLowerInvariant();
                            if (ft == "link_interruption")
                            {
                                EmitEvent("FAULT_APPLIED", rule.FaultId, rule.FaultType, motionFrameIndex,
                                    $"Injected controlled HR/2 link interruption at motion frame {motionFrameIndex}.");
                                terminateProxy = true;
                                break;
                            }
                            if (ft == "host_unexpected_exit")
                            {
                                EmitEvent("FAULT_APPLIED", rule.FaultId, rule.FaultType, motionFrameIndex,
                                    $"Terminating child hydrust-host PID {child.Id} at motion frame {motionFrameIndex}.");
                                try { child.Kill(entireProcessTree: true); child.WaitForExit(2000); } catch { }
                                terminateProxy = true;
                                break;
                            }
                            if (ft is "missing_response" or "packet_loss")
                            {
                                EmitEvent("FAULT_APPLIED", rule.FaultId, rule.FaultType, motionFrameIndex,
                                    $"Dropped HR/2 reply ({rule.FaultType}) at motion frame {motionFrameIndex}.");
                                dropReply = true;
                            }
                        }

                        if (terminateProxy)
                        {
                            // Exit abruptly so Runtime sees EOF / crash on HR/2 pipe and fails closed!
                            return 10;
                        }

                        if (dropReply)
                        {
                            // Wait briefly without answering so Runtime hits ReadTimeoutMs cleanly.
                            Thread.Sleep(250);
                            continue;
                        }
                    }

                    // Forward frame to real hydrust-host
                    int reqWireLen = HydroLinkHandshakeV2.EncodeFrame(req.Kind, req.Sequence, req.Payload, txBuf);
                    hrIn.Write(txBuf, 0, reqWireLen);
                    hrIn.Flush();

                    // Read corresponding reply frame from real hydrust-host
                    HydroLinkDecodedFrameV2? reply = ReadNextFrame(hrOut, hrFramer, hrFrames, hrReadBuf);
                    if (reply is null)
                    {
                        EmitEvent("CHILD_EOF", null, null, motionFrameIndex, "Child hydrust-host closed stdout.");
                        return 11;
                    }

                    if (reply.Kind == HydroLinkV2Kind.SessionAck)
                    {
                        EmitEvent("HANDSHAKE_FORWARDED", null, null, 0,
                            $"status={(reply.Payload.Length > 0 ? reply.Payload[0] : 255)} channels={(reply.Payload.Length > 2 ? reply.Payload[2] : 0)}");
                    }

                    byte[] replyPayload = reply.Payload;
                    bool corruptWireCrc = false;

                    if (reply.Kind == HydroLinkV2Kind.MotionTargetAck)
                    {
                        var activeRules = GetActiveRules(cfg.Rules, motionFrameIndex);
                        foreach (var rule in activeRules)
                        {
                            string ft = rule.FaultType.ToLowerInvariant();
                            if (ft is "link_latency" or "delayed_telemetry")
                            {
                                int delayMs = (int)Math.Clamp(GetParam(rule, "delayMs", 150.0), 1.0, 10_000.0);
                                EmitEvent("FAULT_APPLIED", rule.FaultId, rule.FaultType, motionFrameIndex,
                                    $"Injected {delayMs}ms HR/2 reply latency at motion frame {motionFrameIndex}.");
                                Thread.Sleep(delayMs);
                            }
                            else if (ft == "packet_corruption")
                            {
                                EmitEvent("FAULT_APPLIED", rule.FaultId, rule.FaultType, motionFrameIndex,
                                    $"Corrupted HR/2 wire CRC byte at motion frame {motionFrameIndex}.");
                                corruptWireCrc = true;
                            }
                            else if (ft is "reduced_efficiency" or "asymmetric_output" or "response_lag")
                            {
                                // VirtualSimulation domain ONLY (byte 11 == 1)
                                if (replyPayload.Length == 136 && replyPayload[11] == 1)
                                {
                                    replyPayload = (byte[])replyPayload.Clone();
                                    ApplyVirtualActuatorFault(rule, replyPayload, laggedWrench, ref hasLaggedState, out string desc);
                                    EmitEvent("FAULT_APPLIED", rule.FaultId, rule.FaultType, motionFrameIndex, desc);
                                }
                            }
                        }
                    }

                    int repWireLen = HydroLinkHandshakeV2.EncodeFrame(reply.Kind, reply.Sequence, replyPayload, txBuf);
                    if (corruptWireCrc && repWireLen >= 2)
                    {
                        txBuf[repWireLen - 1] ^= 0xFF;
                        txBuf[repWireLen - 2] ^= 0xAA;
                    }

                    rtOut.Write(txBuf, 0, repWireLen);
                    rtOut.Flush();
                }
            }

            return 0;
        }
        finally
        {
            try
            {
                child.StandardInput.Close();
            }
            catch { }

            if (!child.HasExited)
            {
                if (!child.WaitForExit(2000))
                {
                    try { child.Kill(entireProcessTree: true); child.WaitForExit(1500); } catch { }
                }
            }

            EmitEvent("PROXY_SHUTDOWN", null, null, 0, $"childExited={child.HasExited}");
        }
    }

    private static List<ProxyRule> GetActiveRules(List<ProxyRule> rules, int frameIndex)
    {
        var active = new List<ProxyRule>();
        foreach (var r in rules)
        {
            if (frameIndex < r.StartFrame) continue;
            if (r.DurationFrames is { } dur && dur > 0 && frameIndex >= r.StartFrame + dur) continue;
            active.Add(r);
        }
        return active;
    }

    private static double GetParam(ProxyRule rule, string key, double fallback) =>
        rule.Parameters is not null && rule.Parameters.TryGetValue(key, out var val) && double.IsFinite(val)
            ? val
            : fallback;

    private static void ApplyVirtualActuatorFault(
        ProxyRule rule,
        byte[] ackPayload,
        double[] laggedWrench,
        ref bool hasLaggedState,
        out string detail)
    {
        double fx = BinaryPrimitives.ReadDoubleLittleEndian(ackPayload.AsSpan(16, 8));
        double fy = BinaryPrimitives.ReadDoubleLittleEndian(ackPayload.AsSpan(24, 8));
        double fz = BinaryPrimitives.ReadDoubleLittleEndian(ackPayload.AsSpan(32, 8));
        double tx = BinaryPrimitives.ReadDoubleLittleEndian(ackPayload.AsSpan(40, 8));
        double ty = BinaryPrimitives.ReadDoubleLittleEndian(ackPayload.AsSpan(48, 8));
        double tz = BinaryPrimitives.ReadDoubleLittleEndian(ackPayload.AsSpan(56, 8));

        double newFx = fx, newFy = fy, newFz = fz, newTx = tx, newTy = ty, newTz = tz;
        string ft = rule.FaultType.ToLowerInvariant();

        if (ft == "reduced_efficiency")
        {
            double scale = Math.Clamp(GetParam(rule, "efficiencyScale", 0.45), 0.0, 1.0);
            newFx *= scale; newFy *= scale; newFz *= scale;
            newTx *= scale; newTy *= scale; newTz *= scale;
            detail = $"Virtual reduced_efficiency scale={scale:F2}: Fx {fx:F2}->{newFx:F2}N";
        }
        else if (ft == "asymmetric_output")
        {
            double portScale = Math.Clamp(GetParam(rule, "portScale", 0.35), 0.0, 1.0);
            double yawBiasNm = GetParam(rule, "yawBiasNm", 1.8);
            newFx *= (0.5 + 0.5 * portScale);
            newTz += Math.Sign(fx == 0 ? 1.0 : fx) * yawBiasNm;
            detail = $"Virtual asymmetric_output portScale={portScale:F2}: Fx {fx:F2}->{newFx:F2}N, Tz {tz:F2}->{newTz:F2}Nm";
        }
        else // response_lag
        {
            double alpha = Math.Clamp(GetParam(rule, "lagAlpha", 0.20), 0.02, 1.0);
            double[] raw = { fx, fy, fz, tx, ty, tz };
            if (!hasLaggedState)
            {
                Array.Copy(raw, laggedWrench, 6);
                hasLaggedState = true;
            }
            for (int i = 0; i < 6; i++)
                laggedWrench[i] += (raw[i] - laggedWrench[i]) * alpha;

            newFx = laggedWrench[0]; newFy = laggedWrench[1]; newFz = laggedWrench[2];
            newTx = laggedWrench[3]; newTy = laggedWrench[4]; newTz = laggedWrench[5];
            detail = $"Virtual response_lag alpha={alpha:F2}: Fx {fx:F2}->{newFx:F2}N";
        }

        BinaryPrimitives.WriteDoubleLittleEndian(ackPayload.AsSpan(16, 8), newFx);
        BinaryPrimitives.WriteDoubleLittleEndian(ackPayload.AsSpan(24, 8), newFy);
        BinaryPrimitives.WriteDoubleLittleEndian(ackPayload.AsSpan(32, 8), newFz);
        BinaryPrimitives.WriteDoubleLittleEndian(ackPayload.AsSpan(40, 8), newTx);
        BinaryPrimitives.WriteDoubleLittleEndian(ackPayload.AsSpan(48, 8), newTy);
        BinaryPrimitives.WriteDoubleLittleEndian(ackPayload.AsSpan(56, 8), newTz);
    }

    private static HydroLinkDecodedFrameV2? ReadNextFrame(
        Stream stream,
        HydroLinkBoundedStreamFramerV2 framer,
        List<HydroLinkDecodedFrameV2> queue,
        byte[] buf)
    {
        while (queue.Count == 0)
        {
            int read = stream.Read(buf, 0, buf.Length);
            if (read <= 0)
                return null;
            framer.Feed(buf.AsSpan(0, read), queue);
        }

        var frame = queue[0];
        queue.RemoveAt(0);
        return frame;
    }
}
