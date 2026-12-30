using System.Runtime.InteropServices;
using Hydronom.Runtime.Lifecycle;

partial class Program
{
    static async Task<int> Main(string[] args)
    {
        if (args is ["--sil-route"]) return await RunSilRouteAsync();
        if (args is ["--fleet-node", var nodeConfig]) return await RunFleetNodeAsync(nodeConfig);
        if (args is ["--sil-session", var sessionCfgPath]) return await RunSilSessionAsync(sessionCfgPath);
        if (args is ["--hardware-pipeline", var hwConfigPath]) return await RunHardwarePipelineModeAsync(hwConfigPath);
        await using var lifetime = new RuntimeLifetime();
        ConsoleCancelEventHandler cancel = (_, e) =>
        {
            e.Cancel = true;
            lifetime.RequestStop();
        };
        Console.CancelKeyPress += cancel;
        PosixSignalRegistration? termination = null;
        try
        {
            termination = OperatingSystem.IsLinux()
                ? PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
                {
                    context.Cancel = true;
                    lifetime.RequestStop();
                })
                : null;

            if (string.Equals(Environment.GetEnvironmentVariable("HYDRONOM_STOP_ON_STDIN_EOF"), "1", StringComparison.Ordinal))
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var buf = new char[16];
                        while (await Console.In.ReadAsync(buf, 0, buf.Length) > 0) { }
                    }
                    catch
                    {
                        // Pipe closed -> request graceful stop
                    }
                    lifetime.RequestStop();
                });
            }

            await RunRuntimeAsync(lifetime);
        }
        catch (OperationCanceledException) when (lifetime.Token.IsCancellationRequested)
        {
            // Expected operator cancellation or critical service failure already recorded.
        }
        catch (Exception ex)
        {
            lifetime.ReportFailure("runtime", ex);
        }
        finally
        {
            await lifetime.StopAsync();
            termination?.Dispose();
            Console.CancelKeyPress -= cancel;
        }

        if (lifetime.HasFailures)
        {
            foreach (var failure in lifetime.Failures)
                Console.Error.WriteLine($"[RUNTIME FAILED] {failure}");
            return 1;
        }

        Console.WriteLine("Hydronom runtime stopped.");
        return 0;
    }
}
