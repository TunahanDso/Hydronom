using System.Diagnostics;
using Hydronom.ResilienceLab.Domain;

namespace Hydronom.ResilienceLab.Monitoring;

/// <summary>
/// HYD-RL-18 — Independent OS resource and performance monitor for Resilience Lab spawned test processes ONLY.
/// Samples CPU %, Working Set, Private Memory, Peak Memory, Thread Count, and Handle Count at a configurable
/// interval (default 100ms / 10Hz) via System.Diagnostics.Process, separates wall-clock time from simulated
/// mission time, and computes p50/p95/p99 tick latencies from observed HR/2 step timings.
/// </summary>
public sealed class ProcessResourceMonitor : IDisposable
{
    private readonly Process _process;
    private readonly int _samplingIntervalMs;
    private readonly CancellationTokenSource _cts = new();
    private readonly List<double> _cpuSamples = new();
    private readonly List<long> _wsSamples = new();
    private readonly List<long> _privSamples = new();
    private readonly List<int> _threadSamples = new();
    private readonly List<int> _handleSamples = new();
    private long _peakMemoryBytes;
    private readonly Task _samplerTask;

    public ProcessResourceMonitor(Process process, int samplingIntervalMs = 100)
    {
        _process = process ?? throw new ArgumentNullException(nameof(process));
        _samplingIntervalMs = Math.Clamp(samplingIntervalMs, 25, 2000);
        _samplerTask = Task.Run(SampleLoopAsync);
    }

    private async Task SampleLoopAsync()
    {
        TimeSpan? prevCpu = null;
        var sw = Stopwatch.StartNew();
        double prevWallMs = 0.0;
        int cpuCores = Math.Max(1, Environment.ProcessorCount);

        while (!_cts.IsCancellationRequested)
        {
            try
            {
                if (_process.HasExited) break;
                _process.Refresh();

                long ws = _process.WorkingSet64;
                long priv = _process.PrivateMemorySize64;
                long peak = Math.Max(_process.PeakWorkingSet64, ws);
                int threads = _process.Threads.Count;

                _wsSamples.Add(ws);
                _privSamples.Add(priv);
                _threadSamples.Add(threads);
                if (peak > _peakMemoryBytes) _peakMemoryBytes = peak;

                try
                {
                    int handles = _process.HandleCount;
                    if (handles >= 0) _handleSamples.Add(handles);
                }
                catch { /* HandleCount unsupported on some platforms */ }

                var curCpu = _process.TotalProcessorTime;
                double curWallMs = sw.Elapsed.TotalMilliseconds;
                if (prevCpu.HasValue && curWallMs > prevWallMs + 1.0)
                {
                    double cpuDeltaMs = (curCpu - prevCpu.Value).TotalMilliseconds;
                    double pct = Math.Clamp((cpuDeltaMs / ((curWallMs - prevWallMs) * cpuCores)) * 100.0, 0.0, 100.0);
                    _cpuSamples.Add(pct);
                }
                prevCpu = curCpu;
                prevWallMs = curWallMs;
            }
            catch (InvalidOperationException)
            {
                break; // Process exited cleanly during refresh
            }
            catch
            {
                // Best-effort non-intrusive sampling
            }

            try { await Task.Delay(_samplingIntervalMs, _cts.Token); }
            catch (OperationCanceledException) { break; }
        }
    }

    public async Task<ResourceMonitorSummary> StopAndSummarizeAsync(
        double startupSec,
        double wallRuntimeSec,
        double simulationDurationSec,
        double shutdownSec,
        int orphanCount,
        IReadOnlyList<TickTraceRecord> trace)
    {
        _cts.Cancel();
        try { await _samplerTask; } catch { }

        var stepLatenciesMs = trace
            .Where(t => t.HydRustStepNs > 0)
            .Select(t => t.HydRustStepNs / 1_000_000.0)
            .OrderBy(v => v)
            .ToArray();

        double? p50 = Percentile(stepLatenciesMs, 0.50);
        double? p95 = Percentile(stepLatenciesMs, 0.95);
        double? p99 = Percentile(stepLatenciesMs, 0.99);

        return new ResourceMonitorSummary
        {
            MeasurementSource = "System.Diagnostics.Process",
            SamplingIntervalMs = _samplingIntervalMs,
            SampleCount = _wsSamples.Count,
            CpuUsagePercentMean = _cpuSamples.Count > 0 ? _cpuSamples.Average() : 0.0,
            CpuUsagePercentPeak = _cpuSamples.Count > 0 ? _cpuSamples.Max() : 0.0,
            WorkingSetBytesMean = _wsSamples.Count > 0 ? (long)_wsSamples.Average() : 0L,
            WorkingSetBytesPeak = _wsSamples.Count > 0 ? _wsSamples.Max() : 0L,
            PrivateMemoryBytesMean = _privSamples.Count > 0 ? (long)_privSamples.Average() : 0L,
            PrivateMemoryBytesPeak = _privSamples.Count > 0 ? _privSamples.Max() : 0L,
            PeakMemoryBytes = _peakMemoryBytes,
            ThreadCountMean = _threadSamples.Count > 0 ? _threadSamples.Average() : 0.0,
            ThreadCountPeak = _threadSamples.Count > 0 ? _threadSamples.Max() : 0,
            HandleCountPeak = _handleSamples.Count > 0 ? _handleSamples.Max() : null,
            StartupDurationSec = startupSec,
            WallRuntimeDurationSec = wallRuntimeSec,
            SimulationDurationSec = simulationDurationSec,
            RealTimeFactor = wallRuntimeSec > 1e-6 ? simulationDurationSec / wallRuntimeSec : 0.0,
            ShutdownDurationSec = shutdownSec,
            TickLatencyP50Ms = p50,
            TickLatencyP95Ms = p95,
            TickLatencyP99Ms = p99,
            TickLatencySource = stepLatenciesMs.Length > 0 ? "hydRustStepNs" : "unavailable",
            OrphanProcessCount = orphanCount
        };
    }

    public static double? Percentile(double[] sorted, double p)
    {
        if (sorted.Length == 0) return null;
        if (sorted.Length == 1) return sorted[0];
        double idx = p * (sorted.Length - 1);
        int lo = (int)Math.Floor(idx);
        int hi = (int)Math.Ceiling(idx);
        if (lo == hi) return sorted[lo];
        double frac = idx - lo;
        return sorted[lo] + (sorted[hi] - sorted[lo]) * frac;
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
    }
}
