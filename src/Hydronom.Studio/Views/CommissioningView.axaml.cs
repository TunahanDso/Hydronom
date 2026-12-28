using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Hydronom.Studio.Client.Commissioning;
using Hydronom.Studio.Client.ViewModels;

namespace Hydronom.Studio.Views;

public sealed partial class CommissioningView : UserControl
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };

    public CommissioningView() => InitializeComponent();

    private AutonomousCommissioningWorkspaceModel Model => ((StudioShellViewModel)DataContext!).Commissioning;
    private string BaseUrl => (GatewayUrl.Text ?? "").Trim().TrimEnd('/');
    private bool HasGatewayCredentials => BaseUrl.Length > 0 && !string.IsNullOrWhiteSpace(BearerToken.Text);

    private async void Sync(object? sender, RoutedEventArgs e)
    {
        try
        {
            using var request = Authorized(HttpMethod.Get, "status");
            using var response = await Http.SendAsync(request);
            string body = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
            {
                Model.LinkConnected = false;
                ActionStatus.Text = $"Gateway HTTP {(int)response.StatusCode}: {body}";
            }
            else ActionStatus.Text = Model.TryApplyGatewayStatusJson(body, out string error)
                ? $"Synced rev={Model.SessionRevision} from {BaseUrl}" : $"Invalid commissioning payload: {error}";
        }
        catch (Exception ex)
        {
            Model.LinkConnected = false;
            ActionStatus.Text = $"Gateway unreachable: {ex.Message}";
        }
    }

    private async void Promote(object? sender, RoutedEventArgs e)
    {
        string candidate = Model.ShadowModelHash ?? string.Empty;
        if (HasGatewayCredentials) { await Post("promote", new { expectedRevision = Model.SessionRevision, candidateModelHash = candidate }); return; }
        Model.TryPromoteShadowModel(Model.SessionRevision, candidate, DateTimeOffset.UtcNow, out string reason);
        ActionStatus.Text = reason;
    }

    private async void Rollback(object? sender, RoutedEventArgs e)
    {
        if (HasGatewayCredentials) { await Post("rollback", new { expectedRevision = Model.SessionRevision, reason = "STUDIO_OPERATOR_ROLLBACK" }); return; }
        Model.TryRollbackModel(Model.SessionRevision, DateTimeOffset.UtcNow, out string reason);
        ActionStatus.Text = reason;
    }

    private async void CancelExperiment(object? sender, RoutedEventArgs e) => await Post("cancel", new { reason = "STUDIO_OPERATOR_CANCEL" });

    private async Task Post(string action, object payload)
    {
        try
        {
            using var request = Authorized(HttpMethod.Post, action);
            request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var response = await Http.SendAsync(request);
            string body = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode) { ActionStatus.Text = $"HTTP {(int)response.StatusCode}: {body}"; return; }
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.TryGetProperty("snapshot", out var snapshot)) Model.TryApplyGatewayStatusJson(snapshot.GetRawText(), out _);
            ActionStatus.Text = "Gateway OK: " + (document.RootElement.TryGetProperty("reason", out var r) ? r.GetString() ?? "OK" : "OK");
        }
        catch (Exception ex) { ActionStatus.Text = $"Gateway error: {ex.Message}"; }
    }

    private HttpRequestMessage Authorized(HttpMethod method, string action)
    {
        var request = new HttpRequestMessage(method, $"{BaseUrl}/api/v1/commissioning/{action}");
        string token = (BearerToken.Text ?? "").Trim();
        if (token.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }
}
