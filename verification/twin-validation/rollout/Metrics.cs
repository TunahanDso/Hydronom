namespace Hydronom.TwinValidation.Rollout;

internal static class Metrics
{
    public static double? Finite(double? value)
        => value is { } v && double.IsFinite(v) ? v : null;

    public static double WrapDeg(double delta)
    {
        double x = (delta + 180.0) % 360.0;
        if (x < 0) x += 360.0;
        return x - 180.0;
    }

    public static double? Rmse(IReadOnlyList<double> errors)
    {
        if (errors.Count == 0) return null;
        double sum = 0;
        foreach (var e in errors) sum += e * e;
        return Math.Sqrt(sum / errors.Count);
    }

    public static double? Mean(IReadOnlyList<double> values)
        => values.Count == 0 ? null : values.Average();

    public static double? PositionError(double?[] pred, double?[] reference, int[] axes)
    {
        double acc = 0;
        int used = 0;
        foreach (var i in axes)
        {
            var p = Finite(pred[i]);
            var r = Finite(reference[i]);
            if (p is null || r is null) return null;
            acc += (p.Value - r.Value) * (p.Value - r.Value);
            used++;
        }
        return used == 0 ? null : Math.Sqrt(acc);
    }

    public static double? HeadingError(double? predYaw, double? refYaw)
    {
        var p = Finite(predYaw);
        var r = Finite(refYaw);
        if (p is null || r is null) return null;
        return Math.Abs(WrapDeg(p.Value - r.Value));
    }

    public static double? DepthFromZ(double? z, string family)
        => family == "Derun_UUV" ? (Finite(z) is { } v ? -v : null) : null;

    public static double? AltitudeFromZ(double? z, string family)
        => family == "Demirag_VTOL" ? Finite(z) : null;

    public static double? MissingRatio(int missing, int total)
        => total <= 0 ? null : (double)missing / total;

    public static bool HorizontalEstimateValid(string family, double? x, double? y)
    {
        if (Finite(x) is null || Finite(y) is null) return false;
        if (family == "Derun_UUV" && x == 0.0 && y == 0.0) return false;
        return true;
    }

    public static double? FiniteDifference(double? prev, double? cur, double dt)
    {
        var a = Finite(prev);
        var b = Finite(cur);
        if (a is null || b is null || dt <= 0) return null;
        return (b.Value - a.Value) / dt;
    }

    public static double? YawRateDeg(double? prev, double? cur, double dt)
    {
        var a = Finite(prev);
        var b = Finite(cur);
        if (a is null || b is null || dt <= 0) return null;
        return WrapDeg(b.Value - a.Value) / dt;
    }
}
