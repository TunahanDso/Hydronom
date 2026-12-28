using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Hydronom.Contracts;

namespace Hydronom.Studio.Client;

public sealed class GatewayStatusClient(HttpClient http)
{
    private const int MaxBodyBytes = 64 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    // Loopback-only read origin builder preserved for local unauthenticated read-only telemetry.
    public static Uri BuildStatusUri(string address)
    {
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !uri.IsLoopback || !string.IsNullOrEmpty(uri.UserInfo) ||
            uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new ArgumentException("Enter a loopback HTTP(S) Gateway origin, e.g. http://127.0.0.1:5186.");

        return new Uri(uri, RuntimeStatusV1.Path);
    }

    /// <summary>
    /// Builds a validated Gateway endpoint URI. Non-loopback origins strictly require HTTPS.
    /// </summary>
    public static Uri BuildAuthenticatedUri(string address, string relativePath)
    {
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new ArgumentException("Enter a valid HTTP(S) Gateway origin, e.g. http://127.0.0.1:5186 or https://ops.example.com.");

        if (!uri.IsLoopback && uri.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("Remote non-loopback Gateway origins require HTTPS.");

        return new Uri(uri, relativePath);
    }

    public Task<RuntimeStatusV1> ReadAsync(string address, CancellationToken cancellationToken)
        => ReadAsync(address, bearerToken: null, cancellationToken);

    public async Task<RuntimeStatusV1> ReadAsync(string address, string? bearerToken, CancellationToken cancellationToken)
    {
        var uri = string.IsNullOrWhiteSpace(bearerToken)
            ? BuildStatusUri(address)
            : BuildAuthenticatedUri(address, RuntimeStatusV1.Path);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        var token = timeout.Token;

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (!string.IsNullOrWhiteSpace(bearerToken))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken.Trim());

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();

        if (response.Content.Headers.ContentLength is > MaxBodyBytes)
            throw new InvalidDataException("Gateway response exceeds the status limit.");

        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var body = new MemoryStream();
        var buffer = new byte[4096];
        while (true)
        {
            int count = await stream.ReadAsync(buffer.AsMemory(), token);
            if (count == 0) break;
            if (body.Length + count > MaxBodyBytes)
                throw new InvalidDataException("Gateway response exceeds the status limit.");
            body.Write(buffer, 0, count);
        }
        body.Position = 0;
        var status = await JsonSerializer.DeserializeAsync<RuntimeStatusV1>(body, JsonOptions, token);
        if (status is null || !status.IsValid())
            throw new InvalidDataException("Unsupported or invalid Gateway status contract.");
        return status;
    }

    /// <summary>
    /// Submits an authenticated <see cref="OperatorCommandV1"/> to the Gateway command endpoint.
    /// </summary>
    public async Task<CommandAckV1> SendCommandAsync(
        string address,
        OperatorCommandV1 command,
        string bearerToken,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (string.IsNullOrWhiteSpace(bearerToken))
            throw new ArgumentException("A bearer token is required to submit operator commands.", nameof(bearerToken));
        if (!command.IsValid())
            throw new ArgumentException("OperatorCommandV1 failed local contract validation.", nameof(command));

        var uri = BuildAuthenticatedUri(address, "/api/v1/commands");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var token = timeout.Token;

        var json = JsonSerializer.Serialize(command, HydronomContractJson.DefaultOptions);
        using var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken.Trim());

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        var responseText = await response.Content.ReadAsStringAsync(token);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Gateway rejected command with {(int)response.StatusCode}: {responseText}", null, response.StatusCode);

        var ack = JsonSerializer.Deserialize<CommandAckV1>(responseText, HydronomContractJson.DefaultOptions);
        if (ack is null || !ack.IsValid() || !ack.MatchesCommand(command))
            throw new InvalidDataException("Gateway returned an invalid or mismatched CommandAckV1.");

        return ack;
    }

    public async Task<string> ReadRecentDecisionsAsync(string address, string bearerToken)
    {
        if (string.IsNullOrWhiteSpace(bearerToken) || bearerToken.Any(char.IsControl))
            throw new ArgumentException("A valid bearer token is required");
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(BuildStatusUri(address), "/api/v1/audit?maxCount=20"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(MaxBodyBytes).WaitAsync(timeout.Token);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(timeout.Token));
        var lines = doc.RootElement.EnumerateArray().Select(r =>
            $"{r.GetProperty("timestampUtc")} · {r.GetProperty("vehicleId")} · {r.GetProperty("commandKind")} · {r.GetProperty("decision")} · {r.GetProperty("reasonCode")} · {r.GetProperty("correlationId")}");
        return string.Join(Environment.NewLine, lines.DefaultIfEmpty("No recent decisions"));
    }
}
