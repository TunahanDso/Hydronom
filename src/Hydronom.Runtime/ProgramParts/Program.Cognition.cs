using Hydronom.Runtime.Cognition;
using Hydronom.Runtime.Lifecycle;
using Microsoft.Extensions.Configuration;

partial class Program
{
    private static RuntimeCognitionHost? CreateRuntimeCognition(IConfiguration config, RuntimeLifetime lifetime, string vehicleId)
    {
        var configured = config["Runtime:Cognition:Enabled"];
        if (configured is not null && !bool.TryParse(configured, out _))
            throw new InvalidOperationException("Runtime:Cognition:Enabled must be true or false.");
        if (configured is not null && !bool.Parse(configured))
        {
            Console.WriteLine("[COGNITION] shadow motion comparison disabled.");
            return null;
        }

        var host = new RuntimeCognitionHost(vehicleId);
        lifetime.RegisterCleanup("cognition shadow worker", host.DisposeAsync);
        Console.WriteLine("[COGNITION] simulation shadow: constant velocity + bounded window regression; no control authority.");
        return host;
    }

    private static void EmitCognitionDiagnostics(CognitionDiagnostics snapshot)
    {
        var evaluation = snapshot.LastEvaluation;
        string reference = evaluation is { } e
            ? $"target={e.Baseline.TargetUtc:O} ref={e.Baseline.ReferenceKind} " +
              $"baselineErrorM={e.Baseline.PositionErrorMeters:F4} fittedErrorM=" +
              (e.Adaptive?.PositionErrorMeters.ToString("F4") ?? "unavailable")
            : "evaluation=unavailable";

        Console.WriteLine($"[COGNITION] session={snapshot.SessionId:N} processed={snapshot.Processed} " +
            $"offered={snapshot.Offered} dropped={snapshot.Dropped} rejected={snapshot.Rejected} " +
            $"epochs={snapshot.EpochChanges} window={snapshot.WindowCount} evaluated={snapshot.Evaluated} " +
            $"paired={snapshot.PairedEvaluations} missingReferences={snapshot.MissingReferences} " +
            $"failed={snapshot.Failed} failure={snapshot.Failure ?? "none"} {reference}");
    }
}
