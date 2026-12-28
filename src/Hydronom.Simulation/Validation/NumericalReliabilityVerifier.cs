using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Hydronom.Core.Domain;
using Hydronom.Simulation.Core;

namespace Hydronom.Simulation.Validation;

public sealed record NumericalStabilityLimits(
    double MaxPositionMagnitudeM = 1e5,
    double MaxLinearSpeedMps = 300.0,
    double MaxAngularSpeedRadPerSec = 150.0,
    double MaxEnergyJ = 1e9)
{
    public void Validate()
    {
        if (!double.IsFinite(MaxPositionMagnitudeM) || MaxPositionMagnitudeM <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(MaxPositionMagnitudeM));
        if (!double.IsFinite(MaxLinearSpeedMps) || MaxLinearSpeedMps <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(MaxLinearSpeedMps));
        if (!double.IsFinite(MaxAngularSpeedRadPerSec) || MaxAngularSpeedRadPerSec <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(MaxAngularSpeedRadPerSec));
        if (!double.IsFinite(MaxEnergyJ) || MaxEnergyJ <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(MaxEnergyJ));
    }
}

public sealed record NumericalStabilityCheckResult(
    bool IsStable,
    string ReasonCode,
    string Message);

public sealed record StepConvergenceEntry(
    double DtSeconds,
    int StepCount,
    double ComputedValue,
    double ReferenceValue,
    double AbsoluteError,
    double? RelativeError,
    bool UsedAbsoluteErrorNearZero,
    double? ObservedConvergenceOrder,
    bool HaltedUnstable,
    string Status);

public sealed record StepConvergenceTable(
    string BenchmarkName,
    double BaseDtSeconds,
    double ExpectedMinOrder,
    double? ValidMaxDtSeconds,
    IReadOnlyList<StepConvergenceEntry> Entries,
    bool Passed,
    string MarkdownTable);

public sealed record EnergyBalanceCheckResult(
    double InitialMechanicalEnergyJ,
    double FinalMechanicalEnergyJ,
    double ExternalWorkJ,
    double DissipatedEnergyJ,
    double ResidualJ,
    bool Passed);

public sealed record FrameSignConventionCheckResult(
    bool RightHandedCrossProductOk,
    bool PositiveYawRotatesXToYOk,
    bool PositivePitchRotatesZToXOk,
    bool PositiveRollRotatesYToZOk,
    bool WorldBodyRoundTripOk,
    bool Passed);

/// <summary>
/// Runtime &amp; offline numerical stability guard that explicitly halts diverging or non-finite simulation runs (HYD-P06).
/// </summary>
public static class NumericalStabilityGuard
{
    public static NumericalStabilityCheckResult CheckState(
        RigidBody6DofState state,
        RigidBody6DofParameters parameters,
        NumericalStabilityLimits? limits = null)
    {
        var lim = limits ?? new NumericalStabilityLimits();
        lim.Validate();

        if (!IsFinite(state.PositionWorldM) || !IsFinite(state.LinearVelocityWorldMps) ||
            !IsFinite(state.AngularVelocityBodyRadPerSec) ||
            !double.IsFinite(state.Orientation.Qw) || !double.IsFinite(state.Orientation.Qx) ||
            !double.IsFinite(state.Orientation.Qy) || !double.IsFinite(state.Orientation.Qz))
        {
            return new NumericalStabilityCheckResult(false, "NON_FINITE_STATE", "State contains NaN or Infinity; halting integration.");
        }

        if (state.PositionWorldM.Length > lim.MaxPositionMagnitudeM)
            return new NumericalStabilityCheckResult(false, "POSITION_DIVERGED", $"Position magnitude {state.PositionWorldM.Length:E3} exceeds bound {lim.MaxPositionMagnitudeM:E3}.");

        if (state.LinearVelocityWorldMps.Length > lim.MaxLinearSpeedMps)
            return new NumericalStabilityCheckResult(false, "LINEAR_VELOCITY_DIVERGED", $"Linear speed {state.LinearVelocityWorldMps.Length:E3} exceeds bound {lim.MaxLinearSpeedMps:E3}.");

        if (state.AngularVelocityBodyRadPerSec.Length > lim.MaxAngularSpeedRadPerSec)
            return new NumericalStabilityCheckResult(false, "ANGULAR_VELOCITY_DIVERGED", $"Angular speed {state.AngularVelocityBodyRadPerSec.Length:E3} exceeds bound {lim.MaxAngularSpeedRadPerSec:E3}.");

        double ke = ComputeKineticEnergyJ(state, parameters);
        if (!double.IsFinite(ke) || ke > lim.MaxEnergyJ)
            return new NumericalStabilityCheckResult(false, "ENERGY_BLOWUP", $"Kinetic energy {ke:E3} J exceeds bound {lim.MaxEnergyJ:E3} J.");

        return new NumericalStabilityCheckResult(true, "STABLE", "OK");
    }

    public static double ComputeKineticEnergyJ(RigidBody6DofState state, RigidBody6DofParameters parameters)
    {
        var v = state.LinearVelocityWorldMps;
        double trans = 0.5 * parameters.MassKg * (v.X * v.X + v.Y * v.Y + v.Z * v.Z);
        var w = state.AngularVelocityBodyRadPerSec;
        var iw = parameters.InertiaBody.Multiply(w);
        double rot = 0.5 * Vec3.Dot(w, iw);
        return trans + rot;
    }

    private static bool IsFinite(Vec3 v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);
}

/// <summary>
/// Verifies fixed-step halving/quartering convergence order, near-zero absolute error handling,
/// mechanical energy balance, instability halt behavior, and right-handed frame sign conventions (HYD-P06).
/// </summary>
public static class NumericalReliabilityVerifier
{
    public static StepConvergenceTable RunStepHalvingConvergence(
        string benchmarkName,
        double baseDtSeconds,
        double totalDurationSeconds,
        double expectedMinOrder,
        double referenceValue,
        Func<double, int, (double Value, bool HaltedUnstable, string Status)> runAtDt,
        double nearZeroReferenceThreshold = 1e-6,
        double machineFloorError = 1e-12)
    {
        if (string.IsNullOrWhiteSpace(benchmarkName))
            throw new ArgumentException("benchmarkName is required.", nameof(benchmarkName));
        if (!double.IsFinite(baseDtSeconds) || baseDtSeconds <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(baseDtSeconds));
        if (!double.IsFinite(totalDurationSeconds) || totalDurationSeconds <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(totalDurationSeconds));
        if (!double.IsFinite(expectedMinOrder) || expectedMinOrder <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(expectedMinOrder));
        if (!double.IsFinite(referenceValue))
            throw new ArgumentOutOfRangeException(nameof(referenceValue));
        ArgumentNullException.ThrowIfNull(runAtDt);

        double[] dts = { baseDtSeconds, baseDtSeconds * 0.5, baseDtSeconds * 0.25 };
        bool nearZero = Math.Abs(referenceValue) < nearZeroReferenceThreshold;
        var entries = new List<StepConvergenceEntry>(3);

        for (int i = 0; i < dts.Length; i++)
        {
            double dt = dts[i];
            int steps = (int)Math.Round(totalDurationSeconds / dt, MidpointRounding.AwayFromZero);
            var (computed, halted, status) = runAtDt(dt, steps);

            bool unstable = halted || !double.IsFinite(computed);
            double absErr = unstable ? double.PositiveInfinity : Math.Abs(computed - referenceValue);
            double? relErr = unstable || nearZero ? null : absErr / Math.Abs(referenceValue);

            double? order = null;
            if (i > 0 && !unstable && !entries[i - 1].HaltedUnstable)
            {
                double prevErr = entries[i - 1].AbsoluteError;
                if (prevErr > machineFloorError && absErr > machineFloorError)
                {
                    order = Math.Log(prevErr / absErr, 2.0);
                }
                else if (absErr <= machineFloorError && prevErr <= machineFloorError)
                {
                    // Both solutions already hit machine precision
                    order = expectedMinOrder;
                }
            }

            entries.Add(new StepConvergenceEntry(
                DtSeconds: dt,
                StepCount: steps,
                ComputedValue: computed,
                ReferenceValue: referenceValue,
                AbsoluteError: absErr,
                RelativeError: relErr,
                UsedAbsoluteErrorNearZero: nearZero,
                ObservedConvergenceOrder: order,
                HaltedUnstable: unstable,
                Status: unstable ? $"HALTED_UNSTABLE:{status}" : status));
        }

        bool allStable = entries.TrueForAll(e => !e.HaltedUnstable);
        bool monotonicReduction = allStable &&
            (entries[1].AbsoluteError <= entries[0].AbsoluteError + machineFloorError) &&
            (entries[2].AbsoluteError <= entries[1].AbsoluteError + machineFloorError);

        bool orderOk = allStable &&
            entries[1].ObservedConvergenceOrder is { } o1 && o1 >= expectedMinOrder &&
            entries[2].ObservedConvergenceOrder is { } o2 && o2 >= expectedMinOrder;

        bool passed = allStable && monotonicReduction && orderOk;
        double? validMaxDt = allStable
            ? baseDtSeconds
            : (!entries[1].HaltedUnstable ? dts[1] : (!entries[2].HaltedUnstable ? dts[2] : null));

        var md = BuildMarkdownTable(benchmarkName, entries, passed, validMaxDt);
        return new StepConvergenceTable(benchmarkName, baseDtSeconds, expectedMinOrder, validMaxDt, entries, passed, md);
    }

    public static EnergyBalanceCheckResult VerifyEnergyBalance(
        RigidBody6DofState initialState,
        RigidBody6DofState finalState,
        RigidBody6DofParameters parameters,
        double gravityMps2,
        double externalWorkJ,
        double dissipatedEnergyJ,
        double maxAllowedResidualJ)
    {
        double e0 = NumericalStabilityGuard.ComputeKineticEnergyJ(initialState, parameters)
                  + parameters.MassKg * gravityMps2 * initialState.PositionWorldM.Z;
        double e1 = NumericalStabilityGuard.ComputeKineticEnergyJ(finalState, parameters)
                  + parameters.MassKg * gravityMps2 * finalState.PositionWorldM.Z;

        double residual = Math.Abs((e1 - e0) - (externalWorkJ - dissipatedEnergyJ));
        return new EnergyBalanceCheckResult(e0, e1, externalWorkJ, dissipatedEnergyJ, residual, residual <= maxAllowedResidualJ);
    }

    public static FrameSignConventionCheckResult VerifyFrameSignConventions()
    {
        var x = new Vec3(1, 0, 0);
        var y = new Vec3(0, 1, 0);
        var z = new Vec3(0, 0, 1);

        bool rightHanded = (Vec3.Cross(x, y) - z).Length < 1e-12;

        // +90 deg yaw about +Z rotates +X to +Y (right-hand rule ENU/FLU)
        var yaw90 = new Orientation(0.0, 0.0, 90.0);
        bool yawOk = (yaw90.BodyToWorld(x) - y).Length < 1e-9;

        // +90 deg pitch about +Y rotates +Z to +X (right-hand rule: thumb +Y, fingers curl Z -> X)
        var pitch90 = new Orientation(0.0, 90.0, 0.0);
        bool pitchOk = (pitch90.BodyToWorld(z) - x).Length < 1e-9;

        // +90 deg roll about +X rotates +Y to +Z (right-hand rule: thumb +X, fingers curl Y -> Z)
        var roll90 = new Orientation(90.0, 0.0, 0.0);
        bool rollOk = (roll90.BodyToWorld(y) - z).Length < 1e-9;

        var sampleOri = new Orientation(12.5, -8.25, 47.0);
        var probe = new Vec3(1.5, -2.3, 0.7);
        bool roundTripOk = (sampleOri.WorldToBody(sampleOri.BodyToWorld(probe)) - probe).Length < 1e-12;

        return new FrameSignConventionCheckResult(
            rightHanded, yawOk, pitchOk, rollOk, roundTripOk,
            rightHanded && yawOk && pitchOk && rollOk && roundTripOk);
    }

    private static string BuildMarkdownTable(
        string name,
        IReadOnlyList<StepConvergenceEntry> entries,
        bool passed,
        double? validMaxDt)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"### Convergence Table — {name} (Passed={passed}, ValidMaxDt={(validMaxDt?.ToString("G4", CultureInfo.InvariantCulture) ?? "none")} s)");
        sb.AppendLine("| dt [s] | steps | abs_err | rel_err | near_zero_abs | order_p | status |");
        sb.AppendLine("|---:|---:|---:|---:|:---:|---:|---|");
        foreach (var e in entries)
        {
            string rel = e.RelativeError.HasValue ? e.RelativeError.Value.ToString("E3", CultureInfo.InvariantCulture) : "n/a";
            string ord = e.ObservedConvergenceOrder.HasValue ? e.ObservedConvergenceOrder.Value.ToString("F2", CultureInfo.InvariantCulture) : "—";
            sb.AppendLine($"| {e.DtSeconds.ToString("G5", CultureInfo.InvariantCulture)} | {e.StepCount} | {e.AbsoluteError.ToString("E3", CultureInfo.InvariantCulture)} | {rel} | {e.UsedAbsoluteErrorNearZero} | {ord} | {e.Status} |");
        }
        return sb.ToString();
    }
}
