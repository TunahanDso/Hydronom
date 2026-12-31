using System.Diagnostics;

namespace Hydronom.FleetAcceptance;

public sealed record ProcessSnapshot(int Pid, string Name, double CpuSeconds, double RssMb, bool Alive);

public sealed class ProcessSampler
{
    private readonly Dictionary<int, (double Cpu, DateTime At)> _prev = [];

    public IReadOnlyList<ProcessSnapshot> Sample(IEnumerable<int> pids)
    {
        var list = new List<ProcessSnapshot>();
        foreach (int pid in pids.Distinct())
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                p.Refresh();
                list.Add(new(pid, Describe(pid, p), p.TotalProcessorTime.TotalSeconds, p.WorkingSet64 / 1048576.0, !p.HasExited));
            }
            catch (Exception)
            {
                list.Add(new(pid, "gone", 0, 0, false));
            }
        }
        return list;
    }

    public double? CpuPercent(IReadOnlyList<ProcessSnapshot> now, DateTime at)
    {
        double cpu = 0;
        int n = 0;
        foreach (var s in now.Where(x => x.Alive))
        {
            if (_prev.TryGetValue(s.Pid, out var before))
            {
                double dt = (at - before.At).TotalSeconds;
                if (dt > 0.05)
                {
                    cpu += Math.Max(0, s.CpuSeconds - before.Cpu) / dt;
                    n++;
                }
            }
            _prev[s.Pid] = (s.CpuSeconds, at);
        }
        return n == 0 ? null : 100.0 * cpu / Math.Max(1, Environment.ProcessorCount);
    }

    public static IReadOnlyList<int> FindFleetProcesses()
    {
        var ids = new List<int>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (IsFleetProcess(p.Id, p)) ids.Add(p.Id);
            }
            catch (Exception) { }
            finally { p.Dispose(); }
        }
        return ids;
    }

    public static bool IsGone(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.HasExited; }
        catch (ArgumentException) { return true; }
        catch (InvalidOperationException) { return true; }
    }

    public static bool IsFleetProcess(int pid, Process? process = null)
    {
        string text = CommandLine(pid);
        if (text.Length == 0 && process is not null)
        {
            try { text = process.ProcessName; } catch (Exception) { text = ""; }
        }
        return text.Contains("hydrust-host", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Hydronom.Runtime", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Hydronom.FleetSim", StringComparison.OrdinalIgnoreCase);
    }

    public static string CommandLine(int pid)
    {
        try
        {
            string proc = $"/proc/{pid}/cmdline";
            if (File.Exists(proc))
                return File.ReadAllText(proc).Replace('\0', ' ');
        }
        catch (Exception) { }
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.ProcessName;
        }
        catch (Exception) { return ""; }
    }

    private static string Describe(int pid, Process p)
    {
        string cmd = CommandLine(pid);
        return string.IsNullOrWhiteSpace(cmd) ? p.ProcessName : cmd.Trim();
    }
}
