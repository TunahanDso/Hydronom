using System;
using System.Threading.Tasks;
using Hydronom.Core.Interfaces;
using Hydronom.Runtime.Actuators;

partial class Program
{
    private static async Task ShutdownRuntimeAsync(
        IFrameSource frameSource, ActuatorManager actuatorManager)
    {
        // Release actuator resources even when the input source fails to close.
        try
        {
            actuatorManager.Dispose();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[SHUTDOWN] actuator manager: {ex.Message}");
        }

        if (frameSource is IAsyncDisposable source)
        {
            try { await source.DisposeAsync(); }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[SHUTDOWN] frame source: {ex.Message}");
            }
        }

        Console.WriteLine("Hydronom runtime stopped.");
    }
}
