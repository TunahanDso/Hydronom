using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Hydronom.Contracts;
using Hydronom.Studio.Client;
using Hydronom.Studio.Client.Visualization;

namespace Hydronom.Studio;

public sealed partial class MainWindow
{
    private bool _replay;
    private WriteableBitmap? _bitmap;
    private int _generation;
    private readonly SemaphoreSlim _render = new(1);
    private readonly PersistentNativeVizRenderer _vizRenderer = new(W, H, 128);
    private static readonly HttpClient CommissioningHttp = new() { Timeout = TimeSpan.FromSeconds(5) };

    private static void Show(TextBlock target, Func<string> action)
    {
        try { target.Text = action(); }
        catch (Exception e) { target.Text = e.Message; }
    }

    private void Edit(object? sender, RoutedEventArgs e) => Show(Changes, () =>
    {
        var b = (Button)sender!;
        return ViewModel.EditVehicle((b.Tag ?? b.Content)!.ToString()!, Package.Text ?? "",
            Mass.Text ?? "", Destination.Text ?? "");
    });

    private void Compile(object? sender, RoutedEventArgs e) => Show(PreviewResult, () =>
    {
        PlanPath.Points = [];
        var preview = ViewModel.PreviewRoute(Route.Text ?? "", Fence.Text ?? "");
        var points = ViewModel.PreviewPoints;
        var extent = points.Select(p => Math.Max(Math.Abs(p.X), Math.Abs(p.Y))).DefaultIfEmpty(1).Max();
        double scale = 85 / Math.Max(1, extent);
        PlanPath.Points = points.Select(p => new Point(300 + scale*p.X, 90 - scale*p.Y)).Prepend(new Point(300,90)).ToList();
        return JsonSerializer.Serialize(preview);
    });

    private void Workspace(object? sender, RoutedEventArgs e) =>
        Show(ReplayStatus, () => ViewModel.OpenWorkspace(WorkspaceFile.Text ?? "", true).ToString());

    private void Record(object? sender, RoutedEventArgs e) => Show(ReplayStatus, () =>
    {
        if (ViewModel.History.Count < 2) throw new InvalidOperationException("Need two live samples");
        using var writer = new StreamWriter(File.Open(SceneFile.Text!, FileMode.CreateNew));
        foreach (var scene in ViewModel.History) writer.WriteLine(scene.ToCanonicalJson());
        return $"Saved {ViewModel.History.Count} snapshots";
    });

    private void LoadScene(object? sender, RoutedEventArgs e) => Show(ReplayStatus, () =>
    {
        _playback?.Cancel();
        if (_local != null) throw new InvalidOperationException("End local SIL first");
        ViewModel.LoadReplay(SceneFile.Text!);
        _vizRenderer.ResetContext();
        _replay = true;
        ReplayCursor.Maximum = ViewModel.Replay.Count - 1;
        ReplayCursor.Value = 0;
        Display(ViewModel.Replay[0], ViewModel.Replay.Take(1));
        return $"Loaded {ViewModel.Replay.Count} snapshots · scrub to inspect in 3D Viewport";
    });

    private void Scrub(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_replay) return;
        var index = Math.Clamp((int)e.NewValue, 0, ViewModel.Replay.Count - 1);
        ReplayStatus.Text = $"Frame {index + 1} · {ViewModel.Replay[index].SimTimeSeconds:F3} s";
        Display(ViewModel.Replay[index], ViewModel.Replay.Skip(Math.Max(0, index - 599)).Take(Math.Min(index+1, 600)));
    }

    private CancellationTokenSource? _local;
    private bool _paused;
    private bool _singleStep;

    private async void StartLocal(object? sender, RoutedEventArgs e)
    {
        if (_local != null) return;
        using var stop = new CancellationTokenSource();
        try
        {
            if (_monitor != null) throw new InvalidOperationException("Stop Gateway monitoring before starting isolated SIL");
            var route = ViewModel.PrepareSilRoute(Profile.Text?.Trim() ?? "", Route.Text ?? "", Fence.Text ?? "");
            string runtime = Path.Combine(AppContext.BaseDirectory, "sil", "Hydronom.Runtime.dll");
            if (!File.Exists(runtime))
            {
                var bin = new DirectoryInfo(AppContext.BaseDirectory);
                runtime = Path.GetFullPath(Path.Combine(bin.FullName, "../../../../Hydronom.Runtime/bin", bin.Parent!.Name,
                    bin.Name, "Hydronom.Runtime.dll"));
            }
            await using var session = new SilRouteSession(runtime, route);
            _local = stop;
            _paused = _singleStep = _replay = false;
            _playback?.Cancel();
            ConnectButton.IsEnabled = false;
            ViewModel.SelectedTabIndex = 5;
            var domain = (VizSceneDomainV1)Domain.SelectedIndex;
            ClearScene("Starting local SIL…");
            while (!stop.IsCancellationRequested)
            {
                if (_paused && !_singleStep) { await Task.Delay(30, stop.Token); continue; }
                _singleStep = false;
                var sample = await session.StepAsync(stop.Token);
                stop.Token.ThrowIfCancellationRequested();
                var frame = ViewModel.ObserveLocal(sample, domain);
                SilStatus.Text = $"{sample.ControlMode} · {sample.Sequence} · {sample.Seconds:F2} s";
                await DisplayAsync(frame, ViewModel.History);
                await Task.Delay(50, stop.Token);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) { PreviewResult.Text = SilStatus.Text = ex.Message; }
        finally
        {
            if (_local != null)
            {
                _local = null;
                ConnectButton.IsEnabled = true;
                if (!_closed) ClearScene("SIL ended · saved in session history");
            }
        }
    }

    private void StopLocal(object? sender, RoutedEventArgs e) => _local?.Cancel();

    private void Live(object? sender, RoutedEventArgs e)
    {
        _playback?.Cancel();
        if (_local != null) return;
        _replay = false;
        ClearScene("Waiting for SIL Gateway");
        ReplayStatus.Text = "Replay stopped";
    }

    private CancellationTokenSource? _playback;

    private async void Play(object? sender, RoutedEventArgs e)
    {
        if (_local != null) { _paused = false; return; }
        if (!_replay || _playback != null) return;
        using var stop = new CancellationTokenSource();
        _playback = stop;
        try
        {
            if (ReplayCursor.Value >= ReplayCursor.Maximum) ReplayCursor.Value = 0;
            while (ReplayCursor.Value < ReplayCursor.Maximum)
            {
                var i = (int)ReplayCursor.Value;
                var frames = ViewModel.Replay;
                double seconds = frames[i+1].SimTimeSeconds - frames[i].SimTimeSeconds;
                if (seconds > 86400) throw new InvalidDataException("Gap exceeds one day");
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(.001, seconds)), stop.Token);
                stop.Token.ThrowIfCancellationRequested();
                if (ReplayCursor.Value == i) ReplayCursor.Value = i+1;
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) { RenderStatus.Text = ex.Message; }
        finally { _playback = null; }
    }

    private void Pause(object? sender, RoutedEventArgs e) { _paused = true; _playback?.Cancel(); }

    private void Next(object? sender, RoutedEventArgs e)
    {
        _playback?.Cancel();
        if (_local != null) { _paused = true; _singleStep = true; return; }
        if (_replay && ReplayCursor.Value < ReplayCursor.Maximum) ReplayCursor.Value++;
    }

    private async void ReadAudit(object? sender, RoutedEventArgs e)
    {
        AuditButton.IsEnabled = false;
        AuditStatus.Text = "";
        try
        {
            string token = AuditToken.Text?.Trim() ?? "";
            AuditToken.Text = "";
            AuditStatus.Text = await _gateway.ReadRecentDecisionsAsync(ViewModel.GatewayAddress, token);
        }
        catch (Exception ex) { AuditStatus.Text = ex.Message; }
        finally { AuditButton.IsEnabled = true; }
    }

    private async void Export(object? sender, RoutedEventArgs e)
    {
        ExportButton.IsEnabled = false;
        try
        {
            var worker = Path.Combine(AppContext.BaseDirectory, "hydronom-viz-worker" + (OperatingSystem.IsWindows() ? ".exe" : ""));
            var info = new ProcessStartInfo(worker) { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
            info.ArgumentList.Add(Path.GetFullPath(SceneFile.Text!));
            info.ArgumentList.Add(Path.GetFullPath(VideoDir.Text!));
            info.ArgumentList.Add("mp4");
            using var p = Process.Start(info) ?? throw new IOException("Worker unavailable");
            ReplayStatus.Text = "Rendering…";
            string error = await p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync();
            ReplayStatus.Text = p.ExitCode == 0 ? "Verified replay.mp4" : $"Worker failed ({p.ExitCode}) {error}";
        }
        catch (Exception ex) { ReplayStatus.Text = ex.Message; }
        finally { ExportButton.IsEnabled = true; }
    }

    private async Task PollScene(string address, CancellationToken ct)
    {
        int generation = _generation;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(2500);
            var uri = new Uri(GatewayStatusClient.BuildStatusUri(address), "/snapshot");
            using var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(2 * 1024 * 1024).WaitAsync(timeout.Token);
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(timeout.Token));
            if (!_replay && generation == _generation && !ct.IsCancellationRequested)
                Display(ViewModel.ObserveSimulation(json.RootElement, DateTimeOffset.UtcNow,
                    (VizSceneDomainV1)Domain.SelectedIndex), ViewModel.History);
        }
        catch (Exception ex) { if (!_closed && !_replay && generation == _generation) ClearScene(ex.Message); }
    }

    private void ClearScene(string message)
    {
        _generation++;
        _vizRenderer.ResetContext();
        Viewport.Source = null;
        RenderStatus.Text = message;
    }

    private void Display(VizSceneDeltaV1 frame, IEnumerable<VizSceneDeltaV1> history) => _ = DisplayAsync(frame, history);

    private async Task DisplayAsync(VizSceneDeltaV1 frame, IEnumerable<VizSceneDeltaV1> history)
    {
        int generation = ++_generation;
        var z = history.Select(f => f.Vehicles[0].Z).ToArray();
        var min = z.Min();
        var max = z.Max();
        Trace.Points = z.Select((value,i) => new Point(i*635d/Math.Max(1,z.Length-1),
            100 - (value-(min+max)/2)*180/Math.Max(0.01,max-min))).ToList();
        ScaleLabel.Text = $"{min:F3} … {max:F3} m · {z.Length} samples";
        await _render.WaitAsync();
        try
        {
            if (generation != _generation || _closed) return;
            var payload = SceneProjectionAdapter.EncodeUtf8Delta(frame);
            string diag = string.Empty;
            bool rendered = await Task.Run(() => _vizRenderer.TryRenderFrameInto(payload, _framePixels, out diag));
            if (generation != _generation || _closed) return;
            if (!rendered)
            {
                Viewport.Source = null;
                RenderStatus.Text = diag;
                return;
            }
            _bitmap ??= new WriteableBitmap(new PixelSize(W,H), new Vector(96,96), PixelFormat.Rgba8888, AlphaFormat.Opaque);
            using (var buffer = _bitmap.Lock())
                for (int y = 0; y < H; y++) Marshal.Copy(_framePixels, y*W*4, buffer.Address+y*buffer.RowBytes, W*4);
            Viewport.Source = _bitmap;
            Viewport.InvalidateVisual();
            RenderStatus.Text = $"{(_replay ? "Replay" : "Live SIL")} · {frame.Vehicles[0].VehicleId} · {frame.SimTimeSeconds:F3} s";
        }
        catch (ObjectDisposedException) when (_closed) { }
        catch (Exception ex) { if (!_closed && generation == _generation) ClearScene(ex.Message); }
        finally { _render.Release(); }
    }

    private async void SyncCommissioningFromGateway(object? sender, RoutedEventArgs e)
    {
        try
        {
            string baseUrl = (CommissioningGatewayUrl.Text ?? "http://localhost:5186").Trim().TrimEnd('/');
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/v1/commissioning/status");
            AttachCommissioningAuth(req);
            using var resp = await CommissioningHttp.SendAsync(req);
            string body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode)
            {
                ViewModel.Commissioning.LinkConnected = false;
                CommissioningActionStatus.Text = $"Gateway HTTP {(int)resp.StatusCode}: {body}";
                return;
            }
            if (ViewModel.Commissioning.TryApplyGatewayStatusJson(body, out string err))
            {
                CommissioningActionStatus.Text = $"Synced rev={ViewModel.Commissioning.SessionRevision} from {baseUrl}";
            }
            else
            {
                CommissioningActionStatus.Text = $"Invalid commissioning payload: {err}";
            }
        }
        catch (Exception ex)
        {
            ViewModel.Commissioning.LinkConnected = false;
            CommissioningActionStatus.Text = $"Gateway unreachable: {ex.Message}";
        }
    }

    private async void PromoteCommissioningModel(object? sender, RoutedEventArgs e)
    {
        var comm = ViewModel.Commissioning;
        string candidate = comm.ShadowModelHash ?? string.Empty;
        string baseUrl = (CommissioningGatewayUrl.Text ?? string.Empty).Trim().TrimEnd('/');
        if (!string.IsNullOrWhiteSpace(baseUrl) && !string.IsNullOrWhiteSpace(CommissioningBearerToken.Text))
        {
            await PostCommissioningActionAsync(
                $"{baseUrl}/api/v1/commissioning/promote",
                JsonSerializer.Serialize(new { expectedRevision = comm.SessionRevision, candidateModelHash = candidate }));
            return;
        }
        comm.TryPromoteShadowModel(comm.SessionRevision, candidate, DateTimeOffset.UtcNow, out string reason);
        CommissioningActionStatus.Text = reason;
    }

    private async void RollbackCommissioningModel(object? sender, RoutedEventArgs e)
    {
        var comm = ViewModel.Commissioning;
        string baseUrl = (CommissioningGatewayUrl.Text ?? string.Empty).Trim().TrimEnd('/');
        if (!string.IsNullOrWhiteSpace(baseUrl) && !string.IsNullOrWhiteSpace(CommissioningBearerToken.Text))
        {
            await PostCommissioningActionAsync(
                $"{baseUrl}/api/v1/commissioning/rollback",
                JsonSerializer.Serialize(new { expectedRevision = comm.SessionRevision, reason = "STUDIO_OPERATOR_ROLLBACK" }));
            return;
        }
        comm.TryRollbackModel(comm.SessionRevision, DateTimeOffset.UtcNow, out string reason);
        CommissioningActionStatus.Text = reason;
    }

    private async void CancelCommissioningExperiment(object? sender, RoutedEventArgs e)
    {
        string baseUrl = (CommissioningGatewayUrl.Text ?? "http://localhost:5186").Trim().TrimEnd('/');
        await PostCommissioningActionAsync(
            $"{baseUrl}/api/v1/commissioning/cancel",
            JsonSerializer.Serialize(new { reason = "STUDIO_OPERATOR_CANCEL" }));
    }

    private async Task PostCommissioningActionAsync(string url, string jsonPayload)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json")
            };
            AttachCommissioningAuth(req);
            using var resp = await CommissioningHttp.SendAsync(req);
            string body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode)
            {
                CommissioningActionStatus.Text = $"HTTP {(int)resp.StatusCode}: {body}";
                return;
            }
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("snapshot", out var snap))
                ViewModel.Commissioning.TryApplyGatewayStatusJson(snap.GetRawText(), out _);
            string reason = doc.RootElement.TryGetProperty("reason", out var r) ? (r.GetString() ?? "OK") : "OK";
            CommissioningActionStatus.Text = $"Gateway OK: {reason}";
        }
        catch (Exception ex)
        {
            CommissioningActionStatus.Text = $"Gateway error: {ex.Message}";
        }
    }

    private void AttachCommissioningAuth(HttpRequestMessage req)
    {
        string token = (CommissioningBearerToken.Text ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(token))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    private const int W = 800, H = 450;
    private readonly byte[] _framePixels = new byte[W * H * 4];
}
