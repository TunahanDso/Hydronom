using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Hydronom.Contracts;
using Hydronom.Studio.Client;
using Hydronom.Studio.Client.ViewModels;

namespace Hydronom.Studio.Views;

/// <summary>Read-only Gateway monitoring. It never sends commands.</summary>
public sealed partial class OperationsView : UserControl, IDisposable
{
    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false });
    private readonly GatewayStatusClient _gateway;
    private CancellationTokenSource? _monitor;
    private bool _closed;

    public OperationsView()
    {
        InitializeComponent();
        _gateway = new GatewayStatusClient(_http);
    }

    private StudioAppViewModel? Studio => DataContext as StudioAppViewModel;

    private async void Connect(object? sender, RoutedEventArgs e)
    {
        if (_monitor is not null || Studio is not { } studio) return;
        var view = studio.Gateway;
        string address = view.GatewayAddress ?? string.Empty;
        try { GatewayStatusClient.BuildStatusUri(address); }
        catch (ArgumentException ex) { view.ApplyGatewayError(ex.Message); return; }

        using var monitor = new CancellationTokenSource();
        _monitor = monitor;
        view.SetMonitoringState(true, "Connecting…");
        try
        {
            while (true)
            {
                try
                {
                    var status = await _gateway.ReadAsync(address, monitor.Token);
                    monitor.Token.ThrowIfCancellationRequested();
                    view.ApplyGatewayStatus(status);
                    await PollScene(studio, address, monitor.Token);
                }
                catch (Exception ex) when (!monitor.IsCancellationRequested && ex is HttpRequestException or IOException or JsonException or OperationCanceledException or InvalidDataException)
                {
                    studio.ShowGatewayScene(null);
                    view.ApplyGatewayError(ex.Message, isTimeout: ex is OperationCanceledException);
                }
                await Task.Delay(TimeSpan.FromSeconds(1), monitor.Token);
            }
        }
        catch (OperationCanceledException) when (monitor.IsCancellationRequested) { }
        finally
        {
            _monitor = null;
            if (!_closed)
            {
                studio.ShowGatewayScene(null);
                SceneStatus.Text = "";
                view.SetMonitoringState(false, "Not monitoring");
            }
        }
    }

    private async Task PollScene(StudioAppViewModel studio, string address, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(2500);
            using var response = await _http.GetAsync(new Uri(GatewayStatusClient.BuildStatusUri(address), "/snapshot"), HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(2 * 1024 * 1024).WaitAsync(timeout.Token);
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(timeout.Token));
            var frame = studio.Gateway.ObserveSimulation(json.RootElement, DateTimeOffset.UtcNow, studio.SelectedVehicle?.Domain ?? VizSceneDomainV1.SurfaceSea);
            studio.ShowGatewayScene(frame);
            SceneStatus.Text = $"SIL · {frame.Vehicles[0].VehicleId} · {frame.SimTimeSeconds:F3} s";
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or IOException or JsonException or OperationCanceledException
            or InvalidDataException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            studio.ShowGatewayScene(null);
            SceneStatus.Text = ex.Message;
        }
    }

    private void Stop(object? sender, RoutedEventArgs e) => _monitor?.Cancel();

    private async void ReadAudit(object? sender, RoutedEventArgs e)
    {
        if (Studio is not { } studio) return;
        AuditButton.IsEnabled = false;
        AuditStatus.Text = "";
        try
        {
            string token = AuditToken.Text?.Trim() ?? "";
            AuditToken.Text = "";
            AuditStatus.Text = await _gateway.ReadRecentDecisionsAsync(studio.Gateway.GatewayAddress, token);
        }
        catch (Exception ex) { AuditStatus.Text = ex.Message; }
        finally { AuditButton.IsEnabled = true; }
    }

    public void Dispose()
    {
        _closed = true;
        _monitor?.Cancel();
        _http.Dispose();
    }
}
