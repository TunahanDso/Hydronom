using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Hydronom.Contracts;
using Hydronom.Studio.Client;

namespace Hydronom.Studio;

public sealed partial class MainWindow : Window
{
    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false });
    private readonly GatewayStatusClient _gateway;
    private CancellationTokenSource? _monitor;
    private bool _closed;

    public MainWindow()
    {
        InitializeComponent();
        _gateway = new GatewayStatusClient(_http);
        Closed += (_, _) =>
        {
            _closed = true;
            _monitor?.Cancel();
            _http.Dispose();
        };
    }

    private async void ConnectClicked(object? sender, RoutedEventArgs e)
    {
        if (_monitor is not null) return;
        string address = GatewayAddress.Text ?? "";
        try { GatewayStatusClient.BuildStatusUri(address); }
        catch (ArgumentException ex) { ConnectionStatus.Text = ex.Message; return; }

        var monitor = new CancellationTokenSource();
        _monitor = monitor;
        ConnectButton.IsEnabled = false;
        StopButton.IsEnabled = true;
        GatewayAddress.IsEnabled = false;
        ConnectionStatus.Text = "Connecting…";

        try
        {
            while (!monitor.IsCancellationRequested)
            {
                try
                {
                    var status = await _gateway.ReadAsync(address, monitor.Token);
                    if (monitor.IsCancellationRequested) break;
                    ShowStatus(status);
                }
                catch (OperationCanceledException) when (monitor.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    if (_closed || monitor.IsCancellationRequested) break;
                    ClearStatus();
                    ConnectionStatus.Text = ex is OperationCanceledException
                        ? "Gateway request timed out · retrying"
                        : $"Gateway observation unavailable · {ex.Message}";
                }
                await Task.Delay(TimeSpan.FromSeconds(1), monitor.Token);
            }
        }
        catch (OperationCanceledException) when (monitor.IsCancellationRequested) { }
        finally
        {
            _monitor = null;
            monitor.Dispose();
            if (!_closed)
            {
                ClearStatus();
                ConnectionStatus.Text = "Not monitoring";
                ConnectButton.IsEnabled = true;
                StopButton.IsEnabled = false;
                GatewayAddress.IsEnabled = true;
            }
        }
    }

    private void StopClicked(object? sender, RoutedEventArgs e) => _monitor?.Cancel();

    private static string FormatTime(DateTimeOffset? value) =>
        value?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? "Not observed";

    private void ShowStatus(RuntimeStatusV1 status)
    {
        ConnectionStatus.Text = "Gateway responding";
        RuntimeLink.Text = RuntimeObservation.LinkLabel(status);
        Messages.Text = status.ReceivedMessages.ToString("N0", CultureInfo.InvariantCulture);
        Vehicle.Text = status.ObservedVehicleId is { Length: > 0 } id
            ? $"{id} · {RuntimeObservation.Freshness(status.ObservedUtc, status.LastVehicleTelemetryUtc)}"
            : "Not observed";
        Sensor.Text = status.RuntimeSensorHealthy is { } healthy
            ? $"{(healthy ? "Reported healthy" : "Reported unhealthy")} · {RuntimeObservation.Freshness(status.ObservedUtc, status.LastRuntimeSensorObservationUtc)}"
            : "Not observed";
        Ingress.Text = FormatTime(status.LastIngressUtc);
        Telemetry.Text = FormatTime(status.LastVehicleTelemetryUtc);
        Observed.Text = $"Gateway observation (UTC): {FormatTime(status.ObservedUtc)}";
    }

    private void ClearStatus()
    {
        RuntimeLink.Text = Messages.Text = Vehicle.Text = Sensor.Text = Ingress.Text = Telemetry.Text = "—";
        Observed.Text = "No current Gateway observation.";
    }
}
