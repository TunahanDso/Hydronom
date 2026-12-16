using System.Net;
using System.Text;
using System.Text.Json;
using Hydronom.Contracts;
using Hydronom.Studio.Client;
using HydronomOps.Gateway.Domain;
using HydronomOps.Gateway.Endpoints;

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
    Console.WriteLine($"PASS: {message}");
}

static async Task Reject<T>(Func<Task> action, string message) where T : Exception
{
    try { await action(); }
    catch (T) { Console.WriteLine($"PASS: {message}"); return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}: {message}");
}

var now = DateTimeOffset.Parse("2026-12-16T00:00:00Z");
var empty = RuntimeStatusV1Endpoints.Project(new VehicleAggregateState(), now);
Check(empty.IsValid() && empty.ObservedVehicleId is null && empty.RuntimeSensorHealthy is null &&
      empty.LastIngressUtc is null && empty.ReceivedMessages == 0,
      "Empty Gateway has no fabricated vehicle or sensor observations.");
Check(RuntimeObservation.LinkLabel(empty) == "Disconnected", "Disconnected is not online.");
var stale = empty with { RuntimeConnected = true, LastIngressUtc = now.AddSeconds(-6) };
Check(RuntimeObservation.LinkLabel(stale).Contains("stale"), "Stale ingress is distinct from transport.");
var fresh = stale with { LastIngressUtc = now.AddSeconds(-1) };
Check(RuntimeObservation.LinkLabel(fresh).Contains("receiving"), "Recent ingress is receiving.");
Check(RuntimeObservation.Freshness(now, now.AddSeconds(1)) == ObservationFreshness.Unknown,
      "Future sample cannot be fresh.");

var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
using var handler = new ReplyHandler(JsonSerializer.Serialize(fresh, json));
using var http = new HttpClient(handler);
var client = new GatewayStatusClient(http);
const string origin = "http://127.0.0.1:5186";
Check(await client.ReadAsync(origin, default) == fresh, "Versioned JSON round trip.");
await Reject<ArgumentException>(() => client.ReadAsync("http://example.com", default), "Remote unauthenticated origin rejected.");
await Reject<ArgumentException>(() => client.ReadAsync(origin + "/path", default), "Non-origin address rejected.");
handler.Body = JsonSerializer.Serialize(fresh with { SchemaVersion = 2 }, json);
await Reject<InvalidDataException>(() => client.ReadAsync(origin, default), "Unknown schema rejected.");
handler.Body = "{}";
await Reject<JsonException>(() => client.ReadAsync(origin, default), "Missing required fields rejected.");
handler.Body = new string('x', 65537);
await Reject<InvalidDataException>(() => client.ReadAsync(origin, default), "Oversize response rejected.");
handler.Body = JsonSerializer.Serialize(fresh, json);
handler.Code = HttpStatusCode.ServiceUnavailable;
await Reject<HttpRequestException>(() => client.ReadAsync(origin, default), "HTTP failure rejected.");
using var cancelled = new CancellationTokenSource();
cancelled.Cancel();
await Reject<OperationCanceledException>(() => client.ReadAsync(origin, cancelled.Token), "Cancellation respected.");
if (args.Length == 1)
{
    using var actualHttp = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false });
    var actual = await new GatewayStatusClient(actualHttp).ReadAsync(args[0], default);
    Check(actual.IsValid() && !actual.RuntimeConnected && actual.ObservedVehicleId is null,
        "Live Gateway endpoint correctly reports absent Runtime.");
}

sealed class ReplyHandler(string body) : HttpMessageHandler
{
    public string Body { get; set; } = body;
    public HttpStatusCode Code { get; set; } = HttpStatusCode.OK;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (request.RequestUri?.AbsolutePath != RuntimeStatusV1.Path)
            throw new InvalidOperationException("Unexpected request path.");
        return Task.FromResult(new HttpResponseMessage(Code)
        {
            Content = new StringContent(Body, Encoding.UTF8, "application/json")
        });
    }
}
