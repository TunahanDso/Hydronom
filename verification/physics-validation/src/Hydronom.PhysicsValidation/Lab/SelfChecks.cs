namespace Hydronom.PhysicsValidation;

public static class SelfChecks
{
    public static IReadOnlyList<TestCaseResult> Run()
    {
        var results = new List<TestCaseResult>();
        results.Add(Check("constant-force-kinematics", () =>
        {
            double v = AnalyticReferences.ConstantForceVelocity(18, 13.5, 1);
            double x = AnalyticReferences.ConstantForcePosition(18, 13.5, 1);
            return Nearly(v, 18.0 / 13.5) && Nearly(x, 0.5 * 18.0 / 13.5);
        }));
        results.Add(Check("linear-drag-limit", () =>
        {
            double v = AnalyticReferences.LinearDragVelocity(100, 13.5, 8, 16, 0);
            return Nearly(v, 2.0, 1e-9);
        }));
        results.Add(Check("quadratic-terminal", () =>
            Nearly(AnalyticReferences.QuadraticDragTerminalVelocity(18, 18), 1.0)));
        results.Add(Check("mixed-terminal-quadratic-limit", () =>
            Nearly(AnalyticReferences.MixedDragTerminalVelocity(18, 0, 18), 1.0, 1e-12)));
        results.Add(Check("free-fall", () =>
            Nearly(AnalyticReferences.FreeFallPosition(1, 10), 10 - 0.5 * AnalyticReferences.StandardGravityMps2)));
        results.Add(Check("buoyancy-neutral-volume", () =>
            Nearly(AnalyticReferences.NeutralVolumeM3(13.5, 997), 13.5 / 997)));
        results.Add(Check("apparent-wind", () =>
            Nearly(AnalyticReferences.ApparentWindSpeed(0, -6, 1.5, 0), Math.Sqrt(1.5 * 1.5 + 36))));
        results.Add(Check("hover-thrust", () =>
            Nearly(AnalyticReferences.HoverThrustN(3.2), 3.2 * 9.80665)));
        results.Add(Check("observed-order-first", () =>
            Nearly(AnalyticReferences.ObservedOrder(0.02, 0.01), 1.0, 1e-12)));
        results.Add(Check("slope-hold", () =>
            AnalyticReferences.HoldsOnSlope(10 * Math.PI / 180, 0.55) &&
            !AnalyticReferences.HoldsOnSlope(40 * Math.PI / 180, 0.55)));
        results.Add(Check("relative-error-undefined-at-zero", () =>
            ErrorMath.Rel(0.1, 0.0) is null && ErrorMath.FmtRel(0.0, null) == "n/a"));
        results.Add(Check("semi-implicit-euler-position", () =>
            Nearly(AnalyticReferences.SemiImplicitEulerPosition(18, 13.5, 0.02, 1.0), 0.68, 1e-12)));
        return results;
    }

    private static TestCaseResult Check(string name, Func<bool> body)
    {
        try
        {
            bool ok = body();
            return new TestCaseResult(name, CheckKind.SelfCheck, ok, ok ? "pass" : "reference mismatch");
        }
        catch (Exception ex)
        {
            return new TestCaseResult(name, CheckKind.SelfCheck, false, ex.Message);
        }
    }

    private static bool Nearly(double a, double b, double tol = 1e-12)
        => Math.Abs(a - b) <= tol;
}
