using Hydronom.Contracts;

namespace Hydronom.Studio.Client.Simulation;

/// <summary>A forecast beside the plant state of its target time. Yaw and speed errors need values that the forecast reported.</summary>
public sealed record ForecastError(SilForecastV1 Forecast, double PositionErrorM, double? DepthErrorM, double? YawErrorDeg, double? SpeedErrorMps)
{
    public double HorizonSeconds => Forecast.TargetSeconds - Forecast.CreatedSeconds;
}

public static class ForecastEvaluation
{
    /// <summary>
    /// Forecasts whose target time had been reached at <paramref name="now"/>, each compared with the recorded state of that target time.
    /// A forecast that was made at 10 s for 12 s has no error before 12 s: the later truth is not used early, not even in a replay.
    /// </summary>
    public static IReadOnlyList<ForecastError> Of(SimulationRun run, double now)
    {
        var errors = new List<ForecastError>();
        if (run.Count == 0) return errors;
        double known = Math.Min(now, run.EndSeconds);
        for (int i = 0, last = run.IndexAt(known); i <= last; i++)
            foreach (var f in run[i].Detail?.Forecasts ?? [])
            {
                if (f.TargetSeconds > known + 1e-9 || f.TargetSeconds < f.CreatedSeconds || f.CreatedSeconds > run[i].Seconds + 1e-6 || f.TargetSeconds < run[0].Seconds) continue;
                var actual = run.Sample(f.TargetSeconds)!;
                errors.Add(new(f, SimulationRun.Distance(f.Position, actual.Position), Math.Abs(f.Position.Z - actual.Position.Z),
                    f.YawDeg is { } yaw ? Math.Abs(Math.IEEERemainder(yaw - actual.YawDeg, 360)) : null,
                    f.VelocityMps is { } v && actual.Detail is { } d ? Math.Abs(SimulationRun.Length(v) - SimulationRun.Speed(d)) : null));
            }
        return errors;
    }
}
