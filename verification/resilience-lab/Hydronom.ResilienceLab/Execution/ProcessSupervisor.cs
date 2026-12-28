using System.Diagnostics;

namespace Hydronom.ResilienceLab.Execution;

/// <summary>
/// Manages ONLY processes spawned by Hydronom Resilience Lab.
/// Never kills or inspects unrelated user/system processes.
/// Guarantees cleanup on timeout, cancellation, or exception, and checks tracked PIDs for orphan survival.
/// </summary>
public sealed class ProcessSupervisor : IDisposable
{
    private readonly object _lock = new();
    private readonly List<Process> _trackedProcesses = new();
    private readonly HashSet<int> _observedChildPids = new();

    public void TrackProcess(Process process)
    {
        lock (_lock)
        {
            _trackedProcesses.Add(process);
        }
    }

    public void RegisterObservedChildPid(int? pid)
    {
        if (pid is > 0)
        {
            lock (_lock)
            {
                _observedChildPids.Add(pid.Value);
            }
        }
    }

    /// <summary>
    /// Counts how many tracked child PIDs (e.g. hydrust-host PIDs reported by our own Runtime session)
    /// are still alive after parent shutdown.
    /// </summary>
    public int CountSurvivingOrphans(int waitGraceMs = 1500)
    {
        int[] pids;
        lock (_lock)
        {
            pids = _observedChildPids.ToArray();
        }

        int aliveCount = 0;
        foreach (int pid in pids)
        {
            try
            {
                using var proc = Process.GetProcessById(pid);
                if (!proc.HasExited && !proc.WaitForExit(waitGraceMs))
                {
                    aliveCount++;
                }
            }
            catch (ArgumentException)
            {
                // Process already exited cleanly.
            }
            catch (InvalidOperationException)
            {
                // Process already exited.
            }
        }

        return aliveCount;
    }

    public void TerminateAllTracked()
    {
        List<Process> snapshot;
        int[] childPids;
        lock (_lock)
        {
            snapshot = new List<Process>(_trackedProcesses);
            childPids = _observedChildPids.ToArray();
        }

        foreach (var proc in snapshot)
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(3000);
                }
            }
            catch
            {
                // Best-effort cleanup of our own spawned processes only.
            }
        }

        foreach (int pid in childPids)
        {
            try
            {
                using var child = Process.GetProcessById(pid);
                if (!child.HasExited)
                {
                    child.Kill(entireProcessTree: true);
                    child.WaitForExit(2000);
                }
            }
            catch
            {
                // Already exited.
            }
        }
    }

    public void Dispose()
    {
        TerminateAllTracked();
        lock (_lock)
        {
            foreach (var proc in _trackedProcesses)
            {
                try { proc.Dispose(); } catch { }
            }
            _trackedProcesses.Clear();
            _observedChildPids.Clear();
        }
    }
}
