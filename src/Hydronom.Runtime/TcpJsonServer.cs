using Hydronom.Core.Domain;
using Hydronom.Runtime.Lifecycle;
using Hydronom.Runtime.Networking;
using Hydronom.Runtime.Control;
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

public class TcpJsonServer
{
    private readonly string _host;
    private readonly int _port;

    private readonly bool _logRawFrames;

    private readonly Action<FusedFrame>? _onFrame;
    private readonly Action<bool, IReadOnlyList<CapabilitySensorInfo>>? _onCapability;

    private readonly ReadOnlyMemory<byte> _defaultSubscribeFrame;

    private static bool VerboseCapabilityLogging =>
        Environment.GetEnvironmentVariable("HYDRONOM_VERBOSE_CAP") == "1";

    private static bool VerboseObstacleDebug =>
        Environment.GetEnvironmentVariable("HYDRONOM_VERBOSE_OBS") == "1";

    private readonly object _peersGate = new();
    private readonly HashSet<TcpEgressPeer> _peers = new();
    private readonly TcpJsonTransportLimits _limits;
    private long _rejectedConnections, _overflowDisconnects, _writeTimeoutDisconnects;
    private long _invalidInboundDisconnects, _rejectedOutboundFrames, _writtenFrames;
    private static readonly UTF8Encoding WireEncoding = new(false, true);

    public TcpJsonTransportSnapshot TransportSnapshot
    {
        get
        {
            lock (_peersGate)
                return new(_peers.Count, Interlocked.Read(ref _rejectedConnections),
                    Interlocked.Read(ref _overflowDisconnects), Interlocked.Read(ref _writeTimeoutDisconnects),
                    Interlocked.Read(ref _invalidInboundDisconnects), Interlocked.Read(ref _rejectedOutboundFrames),
                    Interlocked.Read(ref _writtenFrames));
        }
    }

    // Runtime içine gelen ham satırları dosyaya dökmek için
    private static readonly object _ingressDumpGate = new();

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public readonly record struct CapabilitySensorInfo(
        string? Sensor,
        string? Source,
        string? FrameId,
        double? RateHz,
        bool? Simulate,
        string? Backend,
        string? SimSource
    );

    public readonly record struct DefaultSubscribeOptions(
        bool WantFusedState,
        bool WantExternalState,
        double FusedHz,
        double ExternalHz,
        string PublishSamples
    );

    private readonly bool _allowExternalBind;
    private long _inboundErrorCount;
    private long _outboundErrorCount;
    private long _lastErrorLogUtcTicks;

    public bool AllowExternalBind => _allowExternalBind;
    public long InboundErrorCount => Interlocked.Read(ref _inboundErrorCount);
    public long OutboundErrorCount => Interlocked.Read(ref _outboundErrorCount);

    public TcpJsonServer(
        string host,
        int port,
        Action<FusedFrame>? onFrame = null,
        Action<bool, IReadOnlyList<CapabilitySensorInfo>>? onCapability = null,
        bool logRawFrames = true,
        bool sendDefaultSubscribe = true,
        DefaultSubscribeOptions? defaultSubscribe = null,
        TcpJsonTransportLimits? transportLimits = null,
        bool allowExternalBind = false)
    {
        _limits = transportLimits ?? new();
        _limits.Validate();
        if (string.IsNullOrWhiteSpace(host))
            throw new ArgumentException("TcpJsonServer host cannot be empty.", nameof(host));
        if (port is < 0 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port), "TcpJsonServer port must be in [0, 65535].");
        var resolvedIp = ResolveBindAddress(host, allowExternalBind);
        _host = resolvedIp.ToString();
        _port = port;
        _allowExternalBind = allowExternalBind;
        _onFrame = onFrame;
        _onCapability = onCapability;
        _logRawFrames = logRawFrames;

        var subscription = defaultSubscribe ?? new DefaultSubscribeOptions(
            WantFusedState: true,
            WantExternalState: false,
            FusedHz: 10.0,
            ExternalHz: 10.0,
            PublishSamples: "imu-gps"
        );
        if (sendDefaultSubscribe)
            _defaultSubscribeFrame = EncodeFrame(BuildDefaultSubscribeLine(subscription));
    }

    private static IPAddress ResolveBindAddress(string host, bool allowExternalBind)
    {
        string trimmed = host.Trim();
        if (string.Equals(trimmed, "localhost", StringComparison.OrdinalIgnoreCase))
            return IPAddress.Loopback;
        if (!IPAddress.TryParse(trimmed, out var ip))
            throw new ArgumentException($"Invalid TcpJsonServer bind host '{host}'.", nameof(host));
        if (!allowExternalBind && !IPAddress.IsLoopback(ip))
            throw new InvalidOperationException(
                $"TELEMETRY_EXTERNAL_BIND_FORBIDDEN: TcpJsonServer bind host '{host}' is non-loopback and requires explicit allowExternalBind=true.");
        return ip;
    }

    private void LogRateLimitedError(string category, string message)
    {
        long nowTicks = DateTime.UtcNow.Ticks;
        long prevTicks = Interlocked.Read(ref _lastErrorLogUtcTicks);
        if (nowTicks - prevTicks >= TimeSpan.FromSeconds(1).Ticks &&
            Interlocked.CompareExchange(ref _lastErrorLogUtcTicks, nowTicks, prevTicks) == prevTicks)
        {
            Console.Error.WriteLine($"[TCP-ERR] category={category} inErr={InboundErrorCount} outErr={OutboundErrorCount} msg={message}");
        }
    }

    public async Task StartAsync(CancellationToken ct)
    {
        await using var sessions = new TcpClientSessions("TCP", ct);
        var ip = IPAddress.Parse(_host);
        var listener = new TcpListener(ip, _port);
        listener.Start();
        Console.WriteLine($"[TCP] Listening on {_host}:{_port} ...");

        try
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (ObjectDisposedException) when (ct.IsCancellationRequested)
                {
                    break;
                }

                if (sessions.ActiveCount >= _limits.MaxPeers)
                {
                    Interlocked.Increment(ref _rejectedConnections);
                    client.Dispose();
                    continue;
                }
                Console.WriteLine("[TCP] Client connected.");
                sessions.Start(client, HandleClientAsync);
            }
        }
        finally
        {
            listener.Stop();
            Console.WriteLine("[TCP] Listener stopped.");
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        using (var stream = client.GetStream())
        using (var peer = new TcpEgressPeer(client, _limits, ct, OnPeerStop,
                   () => Interlocked.Increment(ref _writtenFrames)))
        {
            var reader = new BoundedNdjsonReader(stream, _limits.MaxFrameBytes);
            // The greeting enters the FIFO before the peer becomes visible to publishers.
            if (!_defaultSubscribeFrame.IsEmpty && !peer.TryEnqueue(_defaultSubscribeFrame))
                return;

            lock (_peersGate) _peers.Add(peer);
            var writerTask = peer.RunWriterAsync(stream);
            DumpIngress("[TCP-DEBUG] HandleClientAsync started");

            try
            {
                while (!peer.Token.IsCancellationRequested)
                {
                    string? line = await reader.ReadLineAsync(peer.Token).ConfigureAwait(false);
                    DumpIngress($"[TCP-DEBUG] ReadLine returned null={line is null}");

                    if (line == null) break;
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    if (_logRawFrames)
                    {
                        var len = line.Length;
                        var head = line.Length <= 120 ? line : line.Substring(0, 120);
                        var tail = line.Length <= 120 ? line : line.Substring(Math.Max(0, line.Length - 120));

                        Console.WriteLine($"[TCP-RAW] len={len}");
                        Console.WriteLine($"[TCP-RAW-HEAD] {head}");
                        Console.WriteLine($"[TCP-RAW-TAIL] {tail}");
                    }

                    // 1) Önce bu satırı diğer bağlı client'lara aynala.
                    //    Gönderen bağlantıya geri yollamıyoruz.
                    BroadcastFrame(EncodeFrame(line), peer);

                    // 2) Sonra runtime callback mantığını çalıştır.
                    var mtype = FastExtractType(line);

                    // Sadece önemli frame tiplerini dosyaya dök
                    if (string.Equals(mtype, "FusedState", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(mtype, "Capability", StringComparison.OrdinalIgnoreCase))
                    {
                        var len = line.Length;
                        var head = line.Length <= 160 ? line : line.Substring(0, 160);
                        var tail = line.Length <= 160 ? line : line.Substring(Math.Max(0, line.Length - 160));

                        DumpIngress($"[IN] type={mtype} len={len}");
                        DumpIngress($"[IN-HEAD] {head}");
                        DumpIngress($"[IN-TAIL] {tail}");
                    }

                    if (!string.IsNullOrEmpty(mtype))
                    {
                        if (mtype.Equals("Capability", StringComparison.OrdinalIgnoreCase))
                        {
                            if (TryParseCapability(line, out var capPref, out var capSensors))
                            {
                                LogCapability(capPref, capSensors);

                                if (_onCapability is not null)
                                {
                                    var infos = new List<CapabilitySensorInfo>(capSensors.Count);
                                    foreach (var s in capSensors)
                                    {
                                        var ns = NormalizeCapSensor(s);

                                        infos.Add(new CapabilitySensorInfo(
                                            ns.Sensor,
                                            ns.Source,
                                            ns.FrameId,
                                            ns.RateHz,
                                            ns.Simulate,
                                            ns.Backend,
                                            ns.SimSource
                                        ));
                                    }

                                    _onCapability.Invoke(capPref, infos);
                                }
                            }
                            else
                            {
                                Console.WriteLine("[TCP] Capability parse FAILED.");
                                DumpIngress("[PARSE-FAIL] Capability parse FAILED.");
                            }

                            continue;
                        }
                        else if (mtype.Equals("FusedState", StringComparison.OrdinalIgnoreCase))
                        {
                            if (TryTranslateFusedStateToFrame(line, out var ff) && ff is not null)
                            {
                                _onFrame?.Invoke(ff);
                            }
                            else
                            {
                                Console.WriteLine("[TCP] FusedState translate FAILED.");
                                DumpIngress("[PARSE-FAIL] FusedState translate FAILED.");
                            }

                            continue;
                        }
                    }

                    // 3) Eski FusedFrame formatı desteği
                    if (TryDeserializeFrame(line, out var frame) && frame is not null)
                    {
                        _onFrame?.Invoke(frame);
                    }
                }
            }
            catch (InvalidDataException ex)
            {
                Interlocked.Increment(ref _inboundErrorCount);
                peer.Stop(TcpPeerStopReason.InvalidInbound);
                LogRateLimitedError("INVALID_INBOUND_FRAME", ex.Message);
            }
            catch (OperationCanceledException) when (peer.Token.IsCancellationRequested) { }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
            {
                if (!peer.Token.IsCancellationRequested)
                {
                    Interlocked.Increment(ref _inboundErrorCount);
                    LogRateLimitedError("CLIENT_IO_ERROR", ex.Message);
                }
            }
            finally
            {
                lock (_peersGate) _peers.Remove(peer);
                peer.Stop();
                await writerTask.ConfigureAwait(false);
                Console.WriteLine("[TCP] Client disconnected.");
                DumpIngress("[TCP-DEBUG] Client disconnected");
            }
        }
    }

    /// <summary>Offers an NDJSON frame to registered peers without waiting for network delivery.
    /// An overflowing peer is disconnected; this is not a remote acknowledgement.</summary>
    public Task BroadcastAsync(string jsonLine)
    {
        ReadOnlyMemory<byte> frame;
        try { frame = EncodeFrame(jsonLine); }
        catch (ArgumentException)
        {
            Interlocked.Increment(ref _rejectedOutboundFrames);
            Interlocked.Increment(ref _outboundErrorCount);
            throw;
        }
        BroadcastFrame(frame);
        return Task.CompletedTask;
    }

    public Task BroadcastAsync(object obj) => BroadcastAsync(JsonSerializer.Serialize(obj, JsonOpts));

    private void BroadcastFrame(ReadOnlyMemory<byte> frame, TcpEgressPeer? except = null)
    {
        TcpEgressPeer[] snapshot;
        lock (_peersGate) snapshot = new List<TcpEgressPeer>(_peers).ToArray();
        foreach (var peer in snapshot)
            if (!ReferenceEquals(peer, except)) peer.TryEnqueue(frame);
    }

    private ReadOnlyMemory<byte> EncodeFrame(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        // Accept a conventional final LF or CRLF, but do not silently rewrite multiline data.
        if (line.EndsWith("\n", StringComparison.Ordinal))
        {
            line = line[..^1];
            if (line.EndsWith("\r", StringComparison.Ordinal)) line = line[..^1];
        }
        if (string.IsNullOrWhiteSpace(line) || line.IndexOfAny(new[] { '\r', '\n' }) >= 0)
            throw new ArgumentException("Expected one nonempty NDJSON line.", nameof(line));
        int length = WireEncoding.GetByteCount(line);
        if (length >= _limits.MaxFrameBytes)
            throw new ArgumentException("NDJSON frame exceeds the wire-byte limit.", nameof(line));
        var bytes = new byte[length + 1];
        WireEncoding.GetBytes(line.AsSpan(), bytes.AsSpan());
        bytes[^1] = (byte)'\n';
        return bytes;
    }

    private void OnPeerStop(TcpPeerStopReason reason)
    {
        switch (reason)
        {
            case TcpPeerStopReason.Overflow: Interlocked.Increment(ref _overflowDisconnects); break;
            case TcpPeerStopReason.WriteTimeout: Interlocked.Increment(ref _writeTimeoutDisconnects); break;
            case TcpPeerStopReason.InvalidInbound: Interlocked.Increment(ref _invalidInboundDisconnects); break;
        }
        if (reason != TcpPeerStopReason.Closed)
            Console.WriteLine($"[TCP] Peer closed: {reason}");
    }

    private static string BuildDefaultSubscribeLine(DefaultSubscribeOptions opt)
    {
        var streams = new List<string>();
        var rate = new Dictionary<string, double>();

        if (opt.WantFusedState)
        {
            streams.Add("FusedState");
            rate["FusedState"] = opt.FusedHz;
        }

        if (opt.WantExternalState)
        {
            streams.Add("ExternalState");
            rate["ExternalState"] = opt.ExternalHz;
        }

        var payload = new
        {
            type = "StreamSubscribe",
            streams = streams.ToArray(),
            rate_hz = rate,
            publish_samples = opt.PublishSamples,
            external = opt.WantExternalState
        };

        return JsonSerializer.Serialize(payload, JsonOpts);
    }

    private static string FastExtractType(string line)
    {
        try
        {
            int idx = line.IndexOf("\"type\"", StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
                idx = line.IndexOf("\"Type\"", StringComparison.Ordinal);

            if (idx < 0) return "";

            var colon = line.IndexOf(':', idx);
            if (colon < 0) return "";

            var q1 = line.IndexOf('"', colon + 1);
            if (q1 < 0) return "";

            var q2 = line.IndexOf('"', q1 + 1);
            if (q2 < 0) return "";

            return line.Substring(q1 + 1, q2 - q1 - 1);
        }
        catch
        {
            return "";
        }
    }

    private static bool TryParseCapability(string line, out bool preferExternalState, out List<CapSensorDto> sensors)
    {
        preferExternalState = true;
        sensors = new List<CapSensorDto>();

        try
        {
            var dto = JsonSerializer.Deserialize<CapabilityDto>(line, JsonOpts);
            if (dto is null) return false;

            if (dto.PreferExternalState.HasValue)
                preferExternalState = dto.PreferExternalState.Value;

            if (dto.Sensors is not null)
                sensors = dto.Sensors;

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void LogCapability(bool preferExternal, List<CapSensorDto> sensors)
    {
        if (!VerboseCapabilityLogging)
        {
            int count = sensors?.Count ?? 0;
            int simCount = 0;
            int realCount = 0;

            if (sensors is not null)
            {
                foreach (var s in sensors)
                {
                    if (s.Simulate.HasValue)
                    {
                        if (s.Simulate.Value) simCount++;
                        else realCount++;
                    }
                }
            }

            Console.WriteLine($"[CAP] prefer_external_state={preferExternal} sensors={count} sim={simCount} real={realCount}");
            return;
        }

        if (sensors is null || sensors.Count == 0)
        {
            Console.WriteLine($"[CAP] prefer_external_state={preferExternal} (sensors: none)");
            return;
        }

        Console.WriteLine($"[CAP] prefer_external_state={preferExternal} sensors={sensors.Count}");
        foreach (var s in sensors)
        {
            var ns = NormalizeCapSensor(s);

            var sens = ns.Sensor ?? "?";
            var src = ns.Source ?? "?";
            var fid = ns.FrameId ?? "?";
            var rate = ns.RateHz.HasValue ? $"{ns.RateHz:0.#}Hz" : "-";
            var sim = ns.Simulate.HasValue ? (ns.Simulate.Value ? "sim" : "real") : "?";
            var backend = ns.Backend ?? "-";
            var simsrc = ns.SimSource ?? "-";

            Console.WriteLine($"[CAP]  - {sens}:{src} frame={fid} rate={rate} mode={sim} backend={backend} sim_source={simsrc}");
        }
    }

    private static CapSensorDto NormalizeCapSensor(CapSensorDto s)
    {
        if (string.IsNullOrWhiteSpace(s.SimSource) && !string.IsNullOrWhiteSpace(s.Sim_Source))
            s.SimSource = s.Sim_Source;

        return s;
    }

    private static bool TryTranslateFusedStateToFrame(string line, out FusedFrame? frame)
    {
        frame = null;

        try
        {
            var dto = JsonSerializer.Deserialize<FusedStateDto>(line, JsonOpts);
            if (dto is null || dto.Pose is null ||
                (dto.Pose.YawDeg ?? dto.Pose.Yaw ?? dto.Pose.HeadingDeg ?? dto.Pose.Heading) is null) return false;

            var position3D = new Vec3(
                RequireFinite(dto.Pose.X),
                RequireFinite(dto.Pose.Y),
                RequireFinite(dto.Pose.Z)
            );

            var pos2D = new Vec2(position3D.X, position3D.Y);

            var rollDeg = ReadFirstAngle(
                dto.Pose.RollDeg,
                dto.Pose.Roll,
                dto.Pose.R
            );

            var pitchDeg = ReadFirstAngle(
                dto.Pose.PitchDeg,
                dto.Pose.Pitch,
                dto.Pose.P
            );

            var yawDeg = ReadFirstAngle(
                dto.Pose.YawDeg,
                dto.Pose.Yaw,
                dto.Pose.HeadingDeg,
                dto.Pose.Heading
            );

            var orientation = new Orientation(rollDeg, pitchDeg, yawDeg);

            var linearVelocity = dto.Twist is null
                ? Vec3.Zero
                : new Vec3(
                    RequireFinite(dto.Twist.Vx),
                    RequireFinite(dto.Twist.Vy),
                    RequireFinite(dto.Twist.Vz)
                );

            var angularVelocityDegSec = dto.Twist is null
                ? Vec3.Zero
                : new Vec3(
                    ReadFirstAngle(dto.Twist.RollRateDegSec, dto.Twist.Roll_Rate_Deg_Sec, dto.Twist.Roll_Rate, dto.Twist.Wx),
                    ReadFirstAngle(dto.Twist.PitchRateDegSec, dto.Twist.Pitch_Rate_Deg_Sec, dto.Twist.Pitch_Rate, dto.Twist.Wy),
                    ReadFirstAngle(dto.Twist.YawRateDegSec, dto.Twist.Yaw_Rate_Deg_Sec, dto.Twist.Yaw_Rate, dto.Twist.Wz)
                );

            if (dto.T is not double seconds || !double.IsFinite(seconds) || seconds <= 0)
                return false;
            var tsUtc = DateTime.UnixEpoch.AddSeconds(seconds);
            if (tsUtc > DateTime.UtcNow) return false;

            var obstacles = new List<Obstacle>();
            var spatialObstacles = new List<SpatialObstacle>();
            bool hasObstacleObservation = dto.Obstacles is not null;

            if (dto.Obstacles is not null)
            {
                foreach (var o in dto.Obstacles)
                {
                    if (o is null || !TryBuildSpatialObstacle(o, "fused-state", out var spatial) ||
                        spatialObstacles.Count >= PerceptionValidation.MaxObstacleCount)
                        return false;

                    spatialObstacles.Add(spatial);
                    obstacles.Add(spatial.ToLegacy2D());
                }
            }

            if (dto.Inputs is not null)
            {
                foreach (var input in dto.Inputs)
                {
                    if (input is null) continue;

                    var sourceName = input.SourceName;
                    if (!string.Equals(sourceName, "runtime_obstacles", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(sourceName, "lidar_runtime_obstacles", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var obs = input.Data?.Obstacles;
                    if (obs is null) return false;
                    hasObstacleObservation = true;

                    foreach (var ro in obs)
                    {
                        if (ro is null || spatialObstacles.Count >= PerceptionValidation.MaxObstacleCount)
                            return false;

                        var roPosition = new Vec3(
                            RequireFinite(ro.X),
                            RequireFinite(ro.Y),
                            RequireFinite(ro.Z)
                        );

                        var spatial = new SpatialObstacle(
                            Position: roPosition,
                            RadiusM: RequireRadius(ro.R),
                            SizeM: null,
                            Orientation: null,
                            Kind: ro.Kind ?? "RuntimeObstacle",
                            Medium: ro.Medium,
                            Source: sourceName
                        );

                        spatialObstacles.Add(spatial);
                        obstacles.Add(spatial.ToLegacy2D());
                    }
                }
            }

            if (!hasObstacleObservation) return false;
            spatialObstacles = DeduplicateSpatialObstacles(spatialObstacles, 0.15);
            obstacles = new List<Obstacle>(spatialObstacles.Count);
            foreach (var so in spatialObstacles)
                obstacles.Add(so.ToLegacy2D());

            Vec2? target2D = null;
            Vec3? target3D = null;

            if (dto.Target is not null)
            {
                target3D = ReadVec3(dto.Target);
                target2D = new Vec2(target3D.Value.X, target3D.Value.Y);
            }
            else if (dto.Goal is not null)
            {
                target3D = ReadVec3(dto.Goal);
                target2D = new Vec2(target3D.Value.X, target3D.Value.Y);
            }

            if (VerboseObstacleDebug)
            {
                Console.WriteLine(
                    $"[TCP-OBS] pos=({pos2D.X:0.00},{pos2D.Y:0.00},z={position3D.Z:0.00}) " +
                    $"rpy=({orientation.RollDeg:0.0},{orientation.PitchDeg:0.0},{orientation.YawDeg:0.0}) " +
                    $"obs2d={obstacles.Count} obs3d={spatialObstacles.Count}"
                );

                foreach (var o in spatialObstacles)
                {
                    Console.WriteLine(
                        $"[TCP-OBS] obstacle3d ({o.Position.X:0.00},{o.Position.Y:0.00},{o.Position.Z:0.00}) " +
                        $"r={o.RadiusM:0.00} kind={o.Kind ?? "-"} medium={o.Medium ?? "-"} src={o.Source ?? "-"}"
                    );
                }
            }

            frame = new FusedFrame(
                TimestampUtc: tsUtc,
                Position: pos2D,
                HeadingDeg: orientation.YawDeg,
                Obstacles: obstacles,
                Target: target2D
            )
            {
                Position3D = position3D,
                Orientation = orientation,
                LinearVelocity = linearVelocity,
                AngularVelocityDegSec = angularVelocityDegSec,
                SpatialObstacles = spatialObstacles,
                Target3D = target3D
            };

            return PerceptionValidation.ValidFrame(frame);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[TCP] FusedState parse exception: {ex.Message}");
            DumpIngress($"[PARSE-EX] FusedState parse exception: {ex.Message}");
            return false;
        }
    }

    private static List<Obstacle> DeduplicateObstacles(List<Obstacle> src, double mergeDistance)
    {
        if (src.Count <= 1) return src;

        var outList = new List<Obstacle>();

        foreach (var o in src)
        {
            bool merged = false;

            for (int i = 0; i < outList.Count; i++)
            {
                var k = outList[i];
                var dx = o.Position.X - k.Position.X;
                var dy = o.Position.Y - k.Position.Y;
                var d = Math.Sqrt(dx * dx + dy * dy);

                if (d <= mergeDistance)
                {
                    var mx = (o.Position.X + k.Position.X) * 0.5;
                    var my = (o.Position.Y + k.Position.Y) * 0.5;
                    var mr = Math.Max(o.RadiusM, k.RadiusM);

                    outList[i] = new Obstacle(new Vec2(mx, my), mr);
                    merged = true;
                    break;
                }
            }

            if (!merged)
                outList.Add(o);
        }

        return outList;
    }

    private static List<SpatialObstacle> DeduplicateSpatialObstacles(List<SpatialObstacle> src, double mergeDistance)
    {
        if (src.Count <= 1) return src;

        var outList = new List<SpatialObstacle>();

        foreach (var o in src)
        {
            bool merged = false;

            for (int i = 0; i < outList.Count; i++)
            {
                var k = outList[i];

                var dx = o.Position.X - k.Position.X;
                var dy = o.Position.Y - k.Position.Y;
                var dz = o.Position.Z - k.Position.Z;
                var d = Math.Sqrt(dx * dx + dy * dy + dz * dz);

                if (d <= mergeDistance)
                {
                    var mergedPosition = new Vec3(
                        (o.Position.X + k.Position.X) * 0.5,
                        (o.Position.Y + k.Position.Y) * 0.5,
                        (o.Position.Z + k.Position.Z) * 0.5
                    );

                    outList[i] = new SpatialObstacle(
                        Position: mergedPosition,
                        RadiusM: Math.Max(o.RadiusM, k.RadiusM) + d * 0.5,
                        SizeM: o.SizeM ?? k.SizeM,
                        Orientation: o.Orientation ?? k.Orientation,
                        Kind: o.Kind ?? k.Kind,
                        Medium: o.Medium ?? k.Medium,
                        Source: o.Source ?? k.Source
                    );

                    merged = true;
                    break;
                }
            }

            if (!merged)
                outList.Add(o);
        }

        return outList;
    }

    private static bool TryDeserializeFrame(string line, out FusedFrame? frame)
    {
        frame = null;
        try
        {
            var dto = JsonSerializer.Deserialize<FusedFrameDto>(line, JsonOpts);
            if (dto == null || dto.Position is null || dto.Obstacles is null ||
                (dto.YawDeg ?? dto.HeadingDeg) is null || dto.TimestampUtc == default ||
                dto.TimestampUtc.Kind != DateTimeKind.Utc || dto.TimestampUtc > DateTime.UtcNow) return false;

            var position3D = ReadVec3(dto.Position);
            var pos2D = new Vec2(position3D.X, position3D.Y);

            Vec3? target3D = dto.Target is null ? null : ReadVec3(dto.Target);
            Vec2? target2D = target3D.HasValue
                ? new Vec2(target3D.Value.X, target3D.Value.Y)
                : null;

            var obsList = new List<Obstacle>();
            var spatialList = new List<SpatialObstacle>();

            if (dto.Obstacles != null)
            {
                foreach (var o in dto.Obstacles)
                {
                    if (o is null || !TryBuildSpatialObstacle(o, "legacy-frame", out var spatial) ||
                        spatialList.Count >= PerceptionValidation.MaxObstacleCount)
                        return false;

                    spatialList.Add(spatial);
                    obsList.Add(spatial.ToLegacy2D());
                }
            }

            var rollDeg = ReadFirstAngle(dto.RollDeg);
            var pitchDeg = ReadFirstAngle(dto.PitchDeg);
            var yawDeg = ReadFirstAngle(dto.YawDeg, dto.HeadingDeg);

            frame = new FusedFrame(
                TimestampUtc: dto.TimestampUtc,
                Position: pos2D,
                HeadingDeg: yawDeg,
                Obstacles: obsList,
                Target: target2D
            )
            {
                Position3D = position3D,
                Orientation = new Orientation(rollDeg, pitchDeg, yawDeg),
                LinearVelocity = dto.LinearVelocity is null ? Vec3.Zero : ReadVec3(dto.LinearVelocity, requirePlanar: false),
                AngularVelocityDegSec = dto.AngularVelocityDegSec is null ? Vec3.Zero : ReadVec3(dto.AngularVelocityDegSec, requirePlanar: false),
                SpatialObstacles = spatialList,
                Target3D = target3D
            };

            return PerceptionValidation.ValidFrame(frame);
        }
        catch
        {
            return false;
        }
    }

    private static bool TryBuildSpatialObstacle(ObstacleDto dto, string source, out SpatialObstacle spatial)
    {
        spatial = new SpatialObstacle(Vec3.Zero, 0.0);

        Vec3 position;
        if (dto.Position3D is not null)
        {
            position = ReadVec3(dto.Position3D);
        }
        else if (dto.Position is not null)
        {
            position = ReadVec3(dto.Position);
        }
        else
        {
            return false;
        }

        Orientation? orientation = dto.Orientation is null
            ? null
            : new Orientation(
                ReadFirstAngle(dto.Orientation.RollDeg, dto.Orientation.Roll),
                ReadFirstAngle(dto.Orientation.PitchDeg, dto.Orientation.Pitch),
                ReadFirstAngle(dto.Orientation.YawDeg, dto.Orientation.Yaw, dto.Orientation.HeadingDeg)
            );

        var size = dto.SizeM is null ? (Vec3?)null : ReadVec3(dto.SizeM, requirePlanar: false);
        if (size is { } dims && (dims.X < 0 || dims.Y < 0 || dims.Z < 0)) return false;
        spatial = new SpatialObstacle(
            Position: position,
            RadiusM: RequireRadius(dto.RadiusM),
            SizeM: size,
            Orientation: orientation,
            Kind: dto.Kind,
            Medium: dto.Medium,
            Source: dto.Source ?? source
        );

        return true;
    }

    private static Vec3 ReadVec3(Vec3Dto dto, bool requirePlanar = true)
    {
        return new Vec3(
            RequireFinite(requirePlanar ? dto.X : dto.X ?? 0.0),
            RequireFinite(requirePlanar ? dto.Y : dto.Y ?? 0.0),
            RequireFinite(dto.Z));
    }

    private static double RequireFinite(double? value)
    {
        if (value is not { } number || !double.IsFinite(number))
            throw new FormatException("Missing or non-finite numeric observation.");
        return number;
    }

    private static double RequireRadius(double? value)
    {
        double radius = RequireFinite(value);
        if (radius < 0) throw new FormatException("Negative obstacle radius.");
        return radius;
    }

    private static double ReadFirstAngle(params double?[] values)
    {
        // Missing optional axes are zero; any supplied non-finite axis rejects the frame.
        foreach (var value in values)
            if (value.HasValue && !double.IsFinite(value.Value))
                throw new FormatException("Non-finite observation angle.");
        foreach (var value in values)
            if (value.HasValue) return value.Value;
        return 0.0;
    }

    private static void DumpIngress(string text)
    {
        try
        {
            lock (_ingressDumpGate)
            {
                File.AppendAllText("runtime_ingress_dump.log", text + Environment.NewLine);
            }
        }
        catch
        {
        }
    }

    private sealed class CapabilityDto
    {
        public string? Type { get; set; }
        public string? Schema_Version { get; set; }
        public double? T { get; set; }
        public string? Node { get; set; }
        public string? Version { get; set; }
        public List<string>? Streams { get; set; }
        public bool? PreferExternalState { get; set; }
        public List<CapSensorDto>? Sensors { get; set; }
    }

    private sealed class CapSensorDto
    {
        public string? Sensor { get; set; }
        public string? Source { get; set; }
        public string? FrameId { get; set; }
        public double? RateHz { get; set; }
        public bool? Simulate { get; set; }
        public string? Backend { get; set; }
        public string? Sim_Source { get; set; }
        public string? SimSource { get; set; }
    }

    private sealed class FusedStateDto
    {
        public string? Type { get; set; }
        public double? T { get; set; }
        public PoseDto? Pose { get; set; }
        public TwistDto? Twist { get; set; }
        public List<object>? Landmarks { get; set; }
        public List<FusedInputDto>? Inputs { get; set; }
        public List<ObstacleDto>? Obstacles { get; set; }
        public Vec3Dto? Target { get; set; }
        public Vec3Dto? Goal { get; set; }
        public double? Confidence { get; set; }
    }

    private sealed class FusedInputDto
    {
        public string? _source { get; set; }
        public string? Source { get; set; }
        public RuntimeObstacleDataDto? Data { get; set; }

        public string? SourceName =>
            !string.IsNullOrWhiteSpace(Source) ? Source : _source;
    }

    private sealed class RuntimeObstacleDataDto
    {
        public List<RuntimeObstacleDto>? Obstacles { get; set; }
    }

    private sealed class RuntimeObstacleDto
    {
        public double? X { get; set; }
        public double? Y { get; set; }
        public double Z { get; set; }
        public double? R { get; set; }
        public string? Kind { get; set; }
        public string? Medium { get; set; }
    }

    private sealed class PoseDto
    {
        public double? X { get; set; }
        public double? Y { get; set; }
        public double Z { get; set; }

        public double? Roll { get; set; }
        public double? Pitch { get; set; }
        public double? Yaw { get; set; }

        public double? R { get; set; }
        public double? P { get; set; }

        public double? RollDeg { get; set; }
        public double? PitchDeg { get; set; }
        public double? YawDeg { get; set; }

        public double? Heading { get; set; }
        public double? HeadingDeg { get; set; }
    }

    private sealed class TwistDto
    {
        public double Vx { get; set; }
        public double Vy { get; set; }
        public double Vz { get; set; }

        public double? Wx { get; set; }
        public double? Wy { get; set; }
        public double? Wz { get; set; }

        public double? Roll_Rate { get; set; }
        public double? Pitch_Rate { get; set; }
        public double? Yaw_Rate { get; set; }

        public double? RollRateDegSec { get; set; }
        public double? PitchRateDegSec { get; set; }
        public double? YawRateDegSec { get; set; }

        public double? Roll_Rate_Deg_Sec { get; set; }
        public double? Pitch_Rate_Deg_Sec { get; set; }
        public double? Yaw_Rate_Deg_Sec { get; set; }
    }

    private sealed class FusedFrameDto
    {
        public DateTime TimestampUtc { get; set; }

        public Vec3Dto? Position { get; set; }

        public double? HeadingDeg { get; set; }

        public double? RollDeg { get; set; }
        public double? PitchDeg { get; set; }
        public double? YawDeg { get; set; }

        public Vec3Dto? LinearVelocity { get; set; }
        public Vec3Dto? AngularVelocityDegSec { get; set; }

        public List<ObstacleDto>? Obstacles { get; set; }

        public Vec3Dto? Target { get; set; }
    }

    private sealed class Vec3Dto
    {
        public double? X { get; set; }
        public double? Y { get; set; }
        public double Z { get; set; }
    }

    private sealed class ObstacleDto
    {
        public Vec3Dto? Position { get; set; }
        public Vec3Dto? Position3D { get; set; }

        public double? RadiusM { get; set; }

        public Vec3Dto? SizeM { get; set; }
        public OrientationDto? Orientation { get; set; }

        public string? Kind { get; set; }
        public string? Medium { get; set; }
        public string? Source { get; set; }
    }

    private sealed class OrientationDto
    {
        public double? Roll { get; set; }
        public double? Pitch { get; set; }
        public double? Yaw { get; set; }

        public double? RollDeg { get; set; }
        public double? PitchDeg { get; set; }
        public double? YawDeg { get; set; }

        public double? HeadingDeg { get; set; }
    }
}