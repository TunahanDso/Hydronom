using System.Runtime.InteropServices;
using Hydronom.Runtime.Lifecycle;

partial class Program
{
    static async Task<int> Main()
    {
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
