using System.Diagnostics;

namespace Hydronom.Studio.Client;

/// <summary>Starts the Runtime as a separate process. A packaged Runtime carries its own .NET; a source build uses the installed one.</summary>
public static class RuntimeProcess
{
    public static ProcessStartInfo Describe(string runtimeDll, string mode)
    {
        string host = Path.ChangeExtension(runtimeDll, OperatingSystem.IsWindows() ? ".exe" : null)!;
        string core = Path.Combine(Path.GetDirectoryName(runtimeDll)!, OperatingSystem.IsWindows() ? "coreclr.dll" : "libcoreclr.so");
        bool packaged = File.Exists(core) && File.Exists(host);
        var start = new ProcessStartInfo(packaged ? host : "dotnet")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true
        };
        if (!packaged) start.ArgumentList.Add(runtimeDll);
        start.ArgumentList.Add(mode);
        return start;
    }
}
