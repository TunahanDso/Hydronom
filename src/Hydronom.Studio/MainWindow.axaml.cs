using Avalonia.Controls;
using Avalonia.Interactivity;
using Hydronom.Studio.Client;
using Hydronom.Studio.Client.ViewModels;

namespace Hydronom.Studio;

public sealed partial class MainWindow : Window
{
    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false });
    private readonly GatewayStatusClient _gateway;
    private CancellationTokenSource? _monitor;
    private bool _closed;

    public StudioShellViewModel ViewModel { get; }

    public MainWindow() : this(new StudioShellViewModel())
    {
    }

    public MainWindow(StudioShellViewModel viewModel)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = ViewModel;
        InitializeComponent();
        _gateway = new GatewayStatusClient(_http);
        Closed += (_, _) =>
        {
            _closed = true;
            _local?.Cancel();
            _playback?.Cancel();
            _monitor?.Cancel();
            _vizRenderer.Dispose();
            _bitmap?.Dispose();
            _http.Dispose();
        };
    }

    private async void ConnectClicked(object? sender, RoutedEventArgs e)
    {
        if (_monitor is not null) return;
        string address = ViewModel.GatewayAddress ?? string.Empty;
        try { GatewayStatusClient.BuildStatusUri(address); }
        catch (ArgumentException ex)
        {
            ViewModel.ApplyGatewayError(ex.Message);
            return;
        }

        var monitor = new CancellationTokenSource();
        _monitor = monitor;
        ConnectButton.IsEnabled = false;
        StopButton.IsEnabled = true;
        GatewayAddress.IsEnabled = false;
        ViewModel.SetMonitoringState(true, "Connecting…");

        try
        {
            while (!monitor.IsCancellationRequested)
            {
                try
                {
                    var status = await _gateway.ReadAsync(address, monitor.Token);
                    if (monitor.IsCancellationRequested) break;
                    ViewModel.ApplyGatewayStatus(status);
                    if (!_replay) await PollScene(address, monitor.Token);
                }
                catch (OperationCanceledException) when (monitor.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    if (_closed || monitor.IsCancellationRequested) break;
                    if (!_replay) ClearScene(ex.Message);
                    ViewModel.ApplyGatewayError(ex.Message, isTimeout: ex is OperationCanceledException);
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
                if (!_replay) ClearScene("Stopped");
                ViewModel.SetMonitoringState(false, "Not monitoring");
                ConnectButton.IsEnabled = true;
                StopButton.IsEnabled = false;
                GatewayAddress.IsEnabled = true;
            }
        }
    }

    private void StopClicked(object? sender, RoutedEventArgs e) => _monitor?.Cancel();
}
