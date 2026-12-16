using System.Net;
using System.Net.Sockets;
using Hydronom.Core.Domain;
using Hydronom.Core.Modules;
using Hydronom.Runtime.Actuators;
using Hydronom.Runtime.Lifecycle;

await NormalShutdown();
await FailedCleanupStillReleasesOthers();
await CriticalServiceFailure();
await UnexpectedServiceExit();
await BindFailure();
await IdleConnectionShutdown(command: true);
await IdleConnectionShutdown(command: false);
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
