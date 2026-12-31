namespace Hydronom.TwinValidation.Rollout;

internal static class Uncertainty
{
    public const int MinCalibrationSamples = 30;
    public const double TargetCoverage = 0.90;

    public static Dictionary<string, object?> EmpiricalHalfWidth(IReadOnlyList<double> absErrors, double target = TargetCoverage)
    {
        int n = absErrors.Count;
        if (n < MinCalibrationSamples)
        {
            return new Dictionary<string, object?>
            {
                ["status"] = "insufficient_data",
                ["n"] = n,
                ["min_required"] = MinCalibrationSamples,
                ["half_width"] = null,
                ["target_coverage"] = target,
                ["reason"] = "calibration residual count is below the pre-registered minimum"
            };
        }

        var ordered = absErrors.OrderBy(v => v).ToArray();
        int rank = Math.Min(n, Math.Max(1, (int)Math.Ceiling((n + 1) * target)));
        return new Dictionary<string, object?>
        {
            ["status"] = "estimated",
            ["n"] = n,
            ["min_required"] = MinCalibrationSamples,
            ["half_width"] = ordered[rank - 1],
            ["target_coverage"] = target,
            ["reason"] = "empirical absolute-residual quantile on the calibration split only"
        };
    }

    public static Dictionary<string, object?> EvaluateInterval(IReadOnlyList<double> evalAbsErrors, Dictionary<string, object?> calibration, double target = TargetCoverage)
    {
        var half = calibration.GetValueOrDefault("half_width") as double?;
        if (!Equals(calibration.GetValueOrDefault("status"), "estimated") || half is null)
        {
            return new Dictionary<string, object?>
            {
                ["status"] = "insufficient_data",
                ["coverage"] = null,
                ["calibration_error"] = null,
                ["half_width"] = null,
                ["n_eval"] = evalAbsErrors.Count,
                ["reason"] = calibration.GetValueOrDefault("reason") ?? "calibration unavailable"
            };
        }
        if (evalAbsErrors.Count == 0)
        {
            return new Dictionary<string, object?>
            {
                ["status"] = "insufficient_data",
                ["coverage"] = null,
                ["calibration_error"] = null,
                ["half_width"] = half,
                ["n_eval"] = 0,
                ["reason"] = "evaluation split has no scored residuals"
            };
        }

        double coverage = evalAbsErrors.Count(e => e <= half.Value) / (double)evalAbsErrors.Count;
        return new Dictionary<string, object?>
        {
            ["status"] = "estimated",
            ["coverage"] = coverage,
            ["calibration_error"] = Math.Abs(coverage - target),
            ["half_width"] = half,
            ["n_eval"] = evalAbsErrors.Count,
            ["mean_abs_error"] = evalAbsErrors.Average(),
            ["reason"] = "coverage measured on the evaluation split with a calibration-only width"
        };
    }
}
