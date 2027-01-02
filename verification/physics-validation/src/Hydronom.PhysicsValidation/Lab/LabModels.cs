using System.Globalization;
using System.Text.Json.Serialization;

namespace Hydronom.PhysicsValidation;

public enum PlantKind
{
    LiveCoreIntegrator,
    LiveFamilyPhysics,
    LiveRuntimeSequence,
    LiveVehiclePlant,
    SimulationLibrary
}

public enum CheckKind
{
    SelfCheck,
    PlantValidation,
    KnownDefect
}

public enum Outcome
{
    Pass,
    Fail,
    Absent,
    Unmeasured
}

public sealed record ExperimentRecord
{
    public required string ExperimentId { get; init; }
    public required string TitleTr { get; init; }
    public required string PlantLabel { get; init; }
    public required PlantKind Plant { get; init; }
    public required CheckKind Check { get; init; }
    public required string VehicleFamily { get; init; }
    public required string AnalyticReference { get; init; }
    public required string Assumptions { get; init; }
    public required string Units { get; init; }
    public required string ExpectedBehavior { get; init; }
    public required string MeasuredResult { get; init; }
    public double? ExpectedValue { get; init; }
    public double? MeasuredValue { get; init; }
    public double? AbsoluteError { get; init; }
    public double? RelativeError { get; init; }
    public required double Tolerance { get; init; }
    public required string ToleranceJustification { get; init; }
    public required string ValidityRange { get; init; }
    public required Outcome Outcome { get; init; }
    public required string CommitUnderTest { get; init; }
    public required int Seed { get; init; }
    public required string Configuration { get; init; }
    public string? FindingIds { get; init; }
    public string? Notes { get; init; }
}

public sealed record ConvergenceSample(
    string ExperimentId,
    string PlantLabel,
    double DtSeconds,
    double AbsoluteError,
    double? ObservedOrder,
    string CommitUnderTest);

public sealed record TestCaseResult(
    string Name,
    CheckKind Kind,
    bool Passed,
    string Detail);

public sealed record LabRunResult
{
    public required string CommitUnderTest { get; init; }
    public required string TestedSourceCommit { get; init; }
    public required string ProductionBaseCommit { get; init; }
    public required bool ProductionSourcesIdenticalToBase { get; init; }
    public required string LabHeadCommit { get; init; }
    public required string HydronomRootLabel { get; init; }
    public required int Seed { get; init; }
    public required string SeedUsage { get; init; }
    public required IReadOnlyList<ExperimentRecord> Experiments { get; init; }
    public required IReadOnlyList<ConvergenceSample> Convergence { get; init; }
    public required IReadOnlyList<TestCaseResult> Tests { get; init; }
}

public static class ErrorMath
{
    public static double Abs(double measured, double expected) => Math.Abs(measured - expected);

    public static double? Rel(double measured, double expected)
    {
        if (!double.IsFinite(measured) || !double.IsFinite(expected))
            return null;
        if (Math.Abs(expected) < 1e-12)
            return null;
        return Math.Abs(measured - expected) / Math.Abs(expected);
    }

    public static string Fmt(double? value)
    {
        if (value is null || !double.IsFinite(value.Value))
            return "unmeasured";
        return value.Value.ToString("G9", CultureInfo.InvariantCulture);
    }

    public static string FmtRel(double? expected, double? relative)
    {
        if (expected is double e && double.IsFinite(e) && Math.Abs(e) < 1e-12)
            return "n/a";
        if (relative is null || !double.IsFinite(relative.Value))
            return "unmeasured";
        return relative.Value.ToString("G9", CultureInfo.InvariantCulture);
    }

    public static string FmtOrder(double? order, double absError)
    {
        if (order is double o && double.IsFinite(o) && absError > 1e-12)
            return o.ToString("G9", CultureInfo.InvariantCulture);
        if (order is null && absError > 1e-12)
            return "n/a";
        return "undefined";
    }

    public static Outcome Compare(double measured, double expected, double absTol, double relTol)
    {
        if (!double.IsFinite(measured) || !double.IsFinite(expected))
            return Outcome.Unmeasured;
        double abs = Abs(measured, expected);
        double rel = Rel(measured, expected) ?? double.PositiveInfinity;
        return abs <= absTol || rel <= relTol ? Outcome.Pass : Outcome.Fail;
    }
}

public sealed class LabJsonContext
{
    [JsonPropertyName("commitUnderTest")]
    public string CommitUnderTest { get; set; } = "";
}
