using System;
using Hydronom.Core.Vehicles.Provenance;
using Xunit;

namespace Hydronom.Core.Tests.Vehicles;

public sealed class ParameterProvenanceLedgerTests
{
    private static readonly DateTime EpochUtc = new(2026, 9, 2, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void HydP07_ParameterProvenanceLedger_TracesAllFiveSources_EnforcesAcceptanceIsolation_AndBlocksAssumedFieldClaims()
    {
        var entries = new[]
        {
            new ParameterProvenanceEntry(
                "physical.mass.massKg", 12.0, 11.5, 12.5, "kg",
                ParameterSourceKind.Cad, "SolidWorks assembly mass audit + scale verification", "rev-2026.1", "mech-lead", EpochUtc),
            new ParameterProvenanceEntry(
                "actuation.thrusters[0].maxForwardThrustN", 22.0, 20.5, 23.0, "N",
                ParameterSourceKind.Manufacturer, "Datasheet bollard thrust at 16.0 V", "rev-2026.1", "propulsion-eng", EpochUtc),
            new ParameterProvenanceEntry(
                "physical.hydrodynamics.linearDrag.x", 5.0, 4.2, 5.8, "N*s/m",
                ParameterSourceKind.Experiment, "Towing tank steady-state sweep 0.2..1.5 m/s", "rev-2026.2", "hydro-eng", EpochUtc, "ds-tow-01"),
            new ParameterProvenanceEntry(
                "physical.hydrodynamics.quadraticDrag.y", 32.0, 20.0, 45.0, "N*s^2/m^2",
                ParameterSourceKind.Assumption, "Initial analytical bluff-body drag estimate", "rev-2026.1", "sim-eng", EpochUtc),
            new ParameterProvenanceEntry(
                "physical.hydrodynamics.angularLinearDrag.z", 2.8, 2.0, 3.6, "N*m*s/rad",
                ParameterSourceKind.OnlineEstimate, "Shadow twin residual estimator (unapproved)", "rev-2026.2-shadow", "twin-runtime", EpochUtc)
        };

        var ledger = ParameterProvenanceLedger.Create(
            profileId: "hydronom_surface_mk1",
            vehicleId: "hydronom-surface-mk1",
            profileRevision: "2026.2",
            entries: entries,
            calibrationRunIds: new[] { "run-cal-001", "run-cal-002" });

        // 1. Traceability from result back to field-level provenance
        var massEntry = ledger.TraceParameter("physical.mass.massKg");
        Assert.Equal(ParameterSourceKind.Cad, massEntry.SourceKind);
        Assert.Equal("mech-lead", massEntry.Owner);
        Assert.True(massEntry.CountsAsFieldValidated);

        // 2. Field readiness passes ONLY when all critical parameters are CAD / Experiment / Manufacturer
        var certifiedOnly = ledger.EvaluateFieldReadiness(new[]
        {
            "physical.mass.massKg",
            "actuation.thrusters[0].maxForwardThrustN",
            "physical.hydrodynamics.linearDrag.x"
        });
        Assert.True(certifiedOnly.IsFieldValidated, certifiedOnly.Summary);

        // 3. Negative counter-example: Assumed or unapproved OnlineEstimate coefficient MUST NOT count as field validation!
        var withAssumption = ledger.EvaluateFieldReadiness(new[]
        {
            "physical.mass.massKg",
            "physical.hydrodynamics.quadraticDrag.y"
        });
        Assert.False(withAssumption.IsFieldValidated);
        Assert.Contains(withAssumption.UnverifiedCriticalPaths, p => p.Contains("quadraticDrag.y(Assumption)"));

        var withOnlineEstimate = ledger.EvaluateFieldReadiness(new[]
        {
            "physical.mass.massKg",
            "physical.hydrodynamics.angularLinearDrag.z"
        });
        Assert.False(withOnlineEstimate.IsFieldValidated);
        Assert.Contains(withOnlineEstimate.UnverifiedCriticalPaths, p => p.Contains("angularLinearDrag.z(OnlineEstimate)"));

        // 4. Calibration vs acceptance dataset isolation
        var cleanAcceptance = ledger.VerifyAcceptanceSetIsolation(new[] { "run-acc-001", "run-acc-002" });
        Assert.True(cleanAcceptance.IsIsolated);

        var leakedAcceptance = ledger.VerifyAcceptanceSetIsolation(new[] { "run-acc-001", "run-cal-002" });
        Assert.False(leakedAcceptance.IsIsolated);
        Assert.Contains("run-cal-002", leakedAcceptance.ContaminatedRunIds);

        // 5. Explicit human-approved promotion updates digest immutably
        var promoted = ledger.WithApprovedRevision(
            "2026.3",
            new ParameterProvenanceEntry(
                "physical.hydrodynamics.quadraticDrag.y", 30.5, 28.0, 33.0, "N*s^2/m^2",
                ParameterSourceKind.Experiment, "Lateral bollard & sway tank test", "rev-2026.3", "hydro-eng", EpochUtc.AddDays(1), "ds-tow-02"),
            approverId: "chief-engineer");
        Assert.NotEqual(ledger.LedgerDigestSha256, promoted.LedgerDigestSha256);
        Assert.True(promoted.EvaluateFieldReadiness(new[] { "physical.mass.massKg", "physical.hydrodynamics.quadraticDrag.y" }).IsFieldValidated);
        Assert.Contains("Parameter Provenance Ledger", promoted.ExportMarkdownLedger());
    }

    [Fact]
    public void HydP07_InvalidRangesDuplicatesAndUnapprovedPromotions_FailClosed()
    {
        // Nominal outside [Min, Max]
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ParameterProvenanceLedger.Create("p", "v", "1", new[]
            {
                new ParameterProvenanceEntry("mass", 15.0, 10.0, 12.0, "kg", ParameterSourceKind.Cad, "c", "r", "o", EpochUtc)
            }));

        // Duplicate parameter path
        var e = new ParameterProvenanceEntry("mass", 11.0, 10.0, 12.0, "kg", ParameterSourceKind.Cad, "c", "r", "o", EpochUtc);
        Assert.Throws<InvalidOperationException>(() =>
            ParameterProvenanceLedger.Create("p", "v", "1", new[] { e, e }));

        // Blank approverId blocked
        var ledger = ParameterProvenanceLedger.Create("p", "v", "1", new[] { e });
        Assert.Throws<ArgumentException>(() => ledger.WithApprovedRevision("2", e, approverId: "   "));
    }
}
