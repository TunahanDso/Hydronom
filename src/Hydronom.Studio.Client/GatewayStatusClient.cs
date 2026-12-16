using System.Net.Http.Json;
using System.Text.Json;
using Hydronom.Contracts;

namespace Hydronom.Studio.Client;

public sealed class GatewayStatusClient(HttpClient http)
{
    private const int MaxBodyBytes = 64 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    // The existing Gateway has no authentication boundary. Use a local Gateway or a trusted
    // localhost tunnel; remote access will require a separately reviewed authentication design.
    public static Uri BuildStatusUri(string address)
    {
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !uri.IsLoopback || !string.IsNullOrEmpty(uri.UserInfo) ||
            uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new ArgumentException("Enter a loopback HTTP(S) Gateway origin, e.g. http://127.0.0.1:5186.");

        return new Uri(uri, RuntimeStatusV1.Path);
    }

    public async Task<RuntimeStatusV1> ReadAsync(string address, CancellationToken cancellationToken)
    {
        var uri = BuildStatusUri(address);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        var token = timeout.Token;
        using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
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
}
