using System.Net;
using System.Net.Sockets;
using Hydronom.Core.Domain;
using Hydronom.Core.Modules;
using Hydronom.Runtime.Actuators;
using Hydronom.Runtime.Lifecycle;
using Hydronom.Runtime.Networking;
using System.Text;

await NormalShutdown();
await FailedCleanupStillReleasesOthers();
await CriticalServiceFailure();
await UnexpectedServiceExit();
await BindFailure();
await IdleConnectionShutdown(command: true);
await IdleConnectionShutdown(command: false);
await TcpFrameTransport();
await TcpSlowPeerIsolation();
HostActuatorNeutralization();

Console.WriteLine("PASS: Runtime lifetime, service failure and real loopback shutdown contracts.");

static async Task NormalShutdown()
{
    var released = new List<string>();
    var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    await using var lifetime = new RuntimeLifetime();
    lifetime.RegisterCleanup("first", () => { released.Add("first"); return ValueTask.CompletedTask; });
    lifetime.RegisterCleanup("second", () => { released.Add("second"); return ValueTask.CompletedTask; });
    lifetime.StartCritical("worker", async token =>
    {
        try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
        finally { stopped.SetResult(); }
    });
    lifetime.RequestStop();
    await lifetime.StopAsync();
    await lifetime.StopAsync();
    Check(stopped.Task.IsCompletedSuccessfully, "Critical worker was awaited.");
    Check(released.SequenceEqual(new[] { "second", "first" }), "Resources release once in reverse order.");
    Check(!lifetime.HasFailures, "Ordinary cancellation does not fail the host.");
}

static async Task FailedCleanupStillReleasesOthers()
{
    bool released = false;
    await using var lifetime = new RuntimeLifetime();
    lifetime.RegisterCleanup("remaining", () => { released = true; return ValueTask.CompletedTask; });
    lifetime.RegisterCleanup("faulty", () => ValueTask.FromException(new IOException("Injected cleanup error")));
    await lifetime.StopAsync();
    Check(released, "A failing cleanup cannot skip later resource releases.");
    Check(lifetime.HasFailures && lifetime.Failures.Any(x => x.Contains("faulty")), "Cleanup failure remains visible.");
}

static async Task CriticalServiceFailure()
{
    var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    await using var lifetime = new RuntimeLifetime();
    lifetime.StartCritical("critical", _ => completion.Task);
    completion.SetException(new IOException("Injected service fault"));
    await WaitCancellation(lifetime.Token);
    await lifetime.StopAsync();
    Check(lifetime.HasFailures && lifetime.Failures.Any(x => x.Contains("critical")), "Service fault cancels host and remains visible.");
}

static async Task UnexpectedServiceExit()
{
    await using var lifetime = new RuntimeLifetime();
    try
    {
        lifetime.StartCritical("premature", _ => Task.CompletedTask);
        throw new InvalidOperationException("Unexpected startup success.");
    }
    catch (OperationCanceledException) when (lifetime.Token.IsCancellationRequested) { }
    await lifetime.StopAsync();
    Check(lifetime.HasFailures, "Unexpected service exit blocks startup.");
}

static async Task BindFailure()
{
    var occupied = new TcpListener(IPAddress.Loopback, 0);
    occupied.Start();
    try
    {
        int port = ((IPEndPoint)occupied.LocalEndpoint).Port;
        foreach (bool command in new[] { true, false })
        {
            bool released = false;
            await using var lifetime = new RuntimeLifetime();
            lifetime.RegisterCleanup("already allocated", () => { released = true; return ValueTask.CompletedTask; });
            try
            {
                if (command)
                {
                    var server = new CommandServer("127.0.0.1", port, new SimpleTaskManager());
                    lifetime.StartCritical("occupied command", server.StartAsync);
                }
                else
                {
                    var server = new TcpJsonServer("127.0.0.1", port);
                    lifetime.StartCritical("occupied frame", server.StartAsync);
                }
                throw new InvalidOperationException("A busy local port must not report startup success.");
            }
            catch (OperationCanceledException) when (lifetime.Token.IsCancellationRequested) { }
            await lifetime.StopAsync();
            Check(lifetime.HasFailures && released, "Real port bind failure cancels startup and releases earlier resources.");
        }
    }
    finally { occupied.Stop(); }
}

static async Task IdleConnectionShutdown(bool command)
{
    var reserved = new TcpListener(IPAddress.Loopback, 0);
    reserved.Start();
    int port = ((IPEndPoint)reserved.LocalEndpoint).Port;
    reserved.Stop();

    await using var lifetime = new RuntimeLifetime();
    if (command)
    {
        var server = new CommandServer("127.0.0.1", port, new SimpleTaskManager());
        lifetime.StartCritical("command", server.StartAsync);
    }
    else
    {
        var server = new TcpJsonServer("127.0.0.1", port, logRawFrames: false);
        lifetime.StartCritical("frames", server.StartAsync);
    }
    using var client = new TcpClient();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
    using var reader = new StreamReader(client.GetStream());
    string? greeting = await reader.ReadLineAsync(timeout.Token);
    Check(!string.IsNullOrWhiteSpace(greeting), "Real local connection reaches the server handler.");

    lifetime.RequestStop();
    await lifetime.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
    Check(!lifetime.HasFailures, "Idle client does not prevent a clean service shutdown.");
    using var readTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    try
    {
        string? after = await reader.ReadLineAsync(readTimeout.Token);
        Check(after is null, "Idle client connection closed after shutdown.");
    }
    catch (IOException) { /* Connection reset also means the server closed the socket. */ }
}


static async Task TcpFrameTransport()
{
    int port = ReserveLocalPort();
    var limits = new TcpJsonTransportLimits(MaxPeers: 2, MaxFrameBytes: 1024,
        MaxPendingFrames: 16, MaxPendingBytes: 4096);
    var server = new TcpJsonServer("127.0.0.1", port, logRawFrames: false, transportLimits: limits);
    await using var lifetime = new RuntimeLifetime();
    lifetime.StartCritical("bounded frame listener", server.StartAsync);
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    var token = timeout.Token;
    using var first = new TcpClient();
    using var second = new TcpClient();
    await first.ConnectAsync(IPAddress.Loopback, port, token);
    await second.ConnectAsync(IPAddress.Loopback, port, token);
    using var firstReader = new StreamReader(first.GetStream(), leaveOpen: true);
    using var secondReader = new StreamReader(second.GetStream(), leaveOpen: true);
    Check((await firstReader.ReadLineAsync(token))?.Contains("StreamSubscribe") == true &&
          (await secondReader.ReadLineAsync(token))?.Contains("StreamSubscribe") == true,
        "Each peer receives the greeting before broadcast frames.");

    for (int i = 0; i < 4; i++)
        await server.BroadcastAsync($"{{\"sequence\":{i}}}\r\n");
    for (int i = 0; i < 4; i++)
    {
        string expected = $"{{\"sequence\":{i}}}";
        Check(await firstReader.ReadLineAsync(token) == expected &&
              await secondReader.ReadLineAsync(token) == expected,
            "Each peer receives frames in FIFO order without extra line endings.");
    }

    // Split the UTF-8 sequence across writes and combine two lines in the same write.
    string incoming = "{\"probe\":\"ç\"}";
    byte[] message = Encoding.UTF8.GetBytes(incoming + "\r\n{\"probe\":2}\n");
    int split = Array.IndexOf(message, (byte)0xc3) + 1;
    await first.GetStream().WriteAsync(message.AsMemory(0, split), token);
    await first.GetStream().WriteAsync(message.AsMemory(split), token);
    Check(await secondReader.ReadLineAsync(token) == incoming &&
          await secondReader.ReadLineAsync(token) == "{\"probe\":2}",
        "Fragmented UTF-8 and coalesced NDJSON lines mirror correctly.");
    const string marker = "{\"marker\":true}";
    await server.BroadcastAsync(marker);
    Check(await firstReader.ReadLineAsync(token) == marker &&
          await secondReader.ReadLineAsync(token) == marker, "Sender does not receive its own mirrored lines.");

    using var excess = new TcpClient();
    await excess.ConnectAsync(IPAddress.Loopback, port, token);
    await Until(() => server.TransportSnapshot.RejectedConnections == 1, token);
    Check(server.TransportSnapshot.RegisteredPeers == 2, "Peer admission limit rejects extra sessions.");
    await ExpectClosed(excess, token);

    // Exact wire limit: 1023 ASCII bytes plus LF. Multibyte oversize must be rejected.
    string exact = "\"" + new string('a', 1021) + "\"";
    await server.BroadcastAsync(exact);
    Check(await firstReader.ReadLineAsync(token) == exact && await secondReader.ReadLineAsync(token) == exact,
        "Exactly MaxFrameBytes including LF is accepted.");
    foreach (string invalid in new[] { "\"" + new string('ç', 512) + "\"", "{}\n{}" })
    {
        try
        {
            await server.BroadcastAsync(invalid);
            throw new InvalidOperationException("Invalid outgoing frame was accepted.");
        }
        catch (ArgumentException) { }
    }
    Check(server.TransportSnapshot.RejectedOutboundFrames == 2, "Oversize and multiline outgoing frames are rejected.");

    // No terminating LF is needed to trigger the inbound limit.
    await first.GetStream().WriteAsync(Encoding.UTF8.GetBytes(new string('a', 1024)), token);
    await Until(() => server.TransportSnapshot.InvalidInboundDisconnects == 1 &&
                      server.TransportSnapshot.RegisteredPeers == 1, token);
    await ExpectClosed(first, token);
    await server.BroadcastAsync(marker);
    Check(await secondReader.ReadLineAsync(token) == marker, "An oversized ingress peer cannot poison another connection.");

    // Invalid UTF-8 disconnects rather than inserting replacement characters.
    await second.GetStream().WriteAsync(new byte[] { 0xff, 0x0a }, token);
    await Until(() => server.TransportSnapshot.InvalidInboundDisconnects == 2, token);
    await ExpectClosed(second, token);
    lifetime.RequestStop();
    await lifetime.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
    Check(!lifetime.HasFailures && server.TransportSnapshot.RegisteredPeers == 0,
        "Bounded transport closes and joins all sessions.");
}

static async Task TcpSlowPeerIsolation()
{
    int port = ReserveLocalPort();
    var limits = new TcpJsonTransportLimits(MaxPeers: 2, MaxFrameBytes: 65536,
        MaxPendingFrames: 2, MaxPendingBytes: 65536, WriteTimeoutMs: 2000);
    var server = new TcpJsonServer("127.0.0.1", port, logRawFrames: false,
        sendDefaultSubscribe: false, transportLimits: limits);
    await using var lifetime = new RuntimeLifetime();
    lifetime.StartCritical("slow frame listener", server.StartAsync);
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    var token = timeout.Token;
    using var slow = new TcpClient { ReceiveBufferSize = 1024 };
    await slow.ConnectAsync(IPAddress.Loopback, port, token);
    await Until(() => server.TransportSnapshot.RegisteredPeers == 1, token);

    string payload = "\"" + new string('x', 60000) + "\"";
    for (int i = 0; i < 512 && server.TransportSnapshot.OverflowDisconnects == 0; i++)
        await server.BroadcastAsync(payload);
    await Until(() => server.TransportSnapshot.OverflowDisconnects == 1 &&
                      server.TransportSnapshot.RegisteredPeers == 0, token);
    Check(server.TransportSnapshot.OverflowDisconnects == 1,
        "A non-reading peer exceeds the byte budget and is disconnected, not queued indefinitely.");

    using var healthy = new TcpClient();
    await healthy.ConnectAsync(IPAddress.Loopback, port, token);
    await Until(() => server.TransportSnapshot.RegisteredPeers == 1, token);
    using var reader = new StreamReader(healthy.GetStream());
    await server.BroadcastAsync("{\"healthy\":true}");
    Check(await reader.ReadLineAsync(token) == "{\"healthy\":true}", "Listener accepts a healthy peer after overload.");
    lifetime.RequestStop();
    await lifetime.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
    Check(!lifetime.HasFailures && server.TransportSnapshot.RegisteredPeers == 0,
        "Overflow and active peer shutdown leave no owned sessions.");
}

static int ReserveLocalPort()
{
    var reserved = new TcpListener(IPAddress.Loopback, 0);
    reserved.Start();
    try { return ((IPEndPoint)reserved.LocalEndpoint).Port; }
    finally { reserved.Stop(); }
}

static async Task Until(Func<bool> condition, CancellationToken token)
{
    while (!condition()) await Task.Delay(10, token);
}

static async Task ExpectClosed(TcpClient client, CancellationToken token)
{
    try
    {
        byte[] buffer = new byte[1];
        Check(await client.GetStream().ReadAsync(buffer.AsMemory(), token) == 0, "TCP peer was closed.");
    }
    catch (IOException) { /* Reset is also a closed connection. */ }
}

static void HostActuatorNeutralization()
{
    using var manager = new ActuatorManager();
    manager.OutputSlewRatePerSec = 0;
    manager.Apply(new DecisionCommand(fx: 15, fy: 0, fz: 0, tx: 0, ty: 0, tz: 0));
    Check(manager.Thrusters.Any(x => Math.Abs(x.Current) > 1e-6), "Host allocation test has nonzero output before shutdown.");
    manager.Dispose();
    Check(manager.Thrusters.All(x => x.Current == 0), "Host allocation is neutralized synchronously.");
    Check(manager.LastAllocationReport.Reason == "SHUTDOWN", "Shutdown allocation is explicitly labeled.");
}

static async Task WaitCancellation(CancellationToken token)
{
    try { await Task.Delay(TimeSpan.FromSeconds(5), token); }
    catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    Check(token.IsCancellationRequested, "Critical failure cancelled the lifetime.");
}

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
    Console.WriteLine($"PASS: {message}");
}
