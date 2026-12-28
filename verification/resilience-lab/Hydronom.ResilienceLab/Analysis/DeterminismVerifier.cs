using Hydronom.ResilienceLab.Domain;
using Hydronom.ResilienceLab.Execution;

namespace Hydronom.ResilienceLab.Analysis;

/// <summary>
/// Physically grounded floating-point determinism tolerances (HYD-RL-17).
/// </summary>
public sealed record DeterminismTolerances(
    double PositionM = 1e-9,
    double VelocityMps = 1e-9,
    double OrientationDeg = 1e-6,
    double ForceN = 1e-6,
    double TorqueNm = 1e-6,
    double EnergyWh = 1e-9,
    double TimeSec = 1e-6);

public sealed record NonDeterministicRunMetadata(
    int RunIndex,
    string RunId,
    int RuntimePid,
    int HydRustPid,
    DateTime StartedUtc,
    double WallShutdownSec);

public sealed record DeterminismMaxDeltas(
    double PositionM,
    double EstimatedPositionM,
    double VelocityMps,
    double OrientationDeg,
    double VirtualForceN,
    double VirtualTorqueNm,
    double EnergyWh,
    double FaultApplicationTimeSec);

public sealed record DeterminismVerificationReport(
    string ScenarioId,
    string VehicleFamily,
    int Seed,
    int Repetitions,
    bool IsDeterministic,
    bool TerminalStateIdentical,
    bool TickCountIdentical,
    long? FirstDivergenceTick,
    string? FirstDivergenceComponent,
    string? FirstDivergenceChannel,
    string? FirstDivergenceDetail,
    DeterminismTolerances Tolerances,
    DeterminismMaxDeltas MaxDeltas,
    IReadOnlyList<NonDeterministicRunMetadata> SeparatedNonDeterministicFields,
    string Summary);

/// <summary>
/// HYD-RL-17 — Executes identical scenarios repeatedly under the same seed and configuration,
/// strips non-deterministic OS fields (PID, RunId, wall clock), compares every simulation channel
/// tick-by-tick, and isolates the exact first divergent tick and responsible component.
/// </summary>
public sealed class DeterminismVerifier
{
    private readonly ResolvedRepoPaths _paths;

    public DeterminismVerifier(ResolvedRepoPaths paths)
    {
        _paths = paths;
    }

    public async Task<DeterminismVerificationReport> VerifyAsync(
        ScenarioDefinition scenario,
        int repetitions = 2,
        int? seedOverride = null,
        DeterminismTolerances? tolerances = null,
        CancellationToken ct = default)
    {
        int reps = Math.Clamp(repetitions, 2, 10);
        var tol = tolerances ?? new DeterminismTolerances();
        var runner = new BaselineAndFaultRunner(_paths);
        var runs = new List<ExperimentEvaluationResult>(reps);

        for (int i = 0; i < reps; i++)
        {
            runs.Add(await runner.ExecuteScenarioAsync(scenario, seedOverride: seedOverride, ct: ct));
        }

        return CompareEvaluations(scenario, runs, tol);
    }

    public static DeterminismVerificationReport CompareEvaluations(
        ScenarioDefinition scenario,
        IReadOnlyList<ExperimentEvaluationResult> evals,
        DeterminismTolerances? tolerances = null)
    {
        var tol = tolerances ?? new DeterminismTolerances();
        var nonDet = new List<NonDeterministicRunMetadata>();
        for (int i = 0; i < evals.Count; i++)
        {
            var p = evals[i].FaultRun ?? evals[i].BaselineRun;
            nonDet.Add(new NonDeterministicRunMetadata(
                RunIndex: i,
                RunId: evals[i].ExperimentRunId,
                RuntimePid: p?.RuntimePid ?? 0,
                HydRustPid: p?.HydRustPid ?? 0,
                StartedUtc: p?.StartedUtc ?? DateTime.MinValue,
                WallShutdownSec: p?.ShutdownDurationSec ?? 0.0));
        }

        var refEval = evals[0];
        var refRun = refEval.FaultRun ?? refEval.BaselineRun;

        bool terminalSame = true;
        bool tickCountSame = true;
        long? firstDivTick = null;
        string? firstDivComp = null;
        string? firstDivChan = null;
        string? firstDivDetail = null;

        double maxPos = 0, maxEstPos = 0, maxVel = 0, maxOri = 0, maxForce = 0, maxTorque = 0, maxEnergy = 0, maxFaultTime = 0;

        void RecordDivergence(long tick, string comp, string chan, string detail)
        {
            if (firstDivTick is null || tick < firstDivTick.Value)
            {
                firstDivTick = tick;
                firstDivComp = comp;
                firstDivChan = chan;
                firstDivDetail = detail;
            }
        }

        for (int r = 1; r < evals.Count; r++)
        {
            var curEval = evals[r];
            var curRun = curEval.FaultRun ?? curEval.BaselineRun;

            if (curEval.MissionOutcome != refEval.MissionOutcome ||
                curEval.Classification != refEval.Classification ||
                !string.Equals(curRun?.RawTerminalStatus, refRun?.RawTerminalStatus, StringComparison.Ordinal))
            {
                terminalSame = false;
                RecordDivergence(Math.Min(refRun?.TotalTicks ?? 0, curRun?.TotalTicks ?? 0),
                    "MissionSupervisor", "TerminalStatus",
                    $"Run 0={refRun?.RawTerminalStatus}({refEval.Classification}) vs Run {r}={curRun?.RawTerminalStatus}({curEval.Classification})");
            }

            if ((refRun?.TotalTicks ?? 0) != (curRun?.TotalTicks ?? 0))
            {
                tickCountSame = false;
                RecordDivergence(Math.Min(refRun?.TotalTicks ?? 0, curRun?.TotalTicks ?? 0),
                    "SimulationLoop", "TickCount",
                    $"Run 0 ticks={refRun?.TotalTicks} vs Run {r} ticks={curRun?.TotalTicks}");
            }

            // Fault application time comparison
            for (int fi = 0; fi < Math.Min(refEval.FaultProofs.Count, curEval.FaultProofs.Count); fi++)
            {
                double t0 = refEval.FaultProofs[fi].AppliedAtSimSec ?? 0.0;
                double t1 = curEval.FaultProofs[fi].AppliedAtSimSec ?? 0.0;
                double df = Math.Abs(t1 - t0);
                if (df > maxFaultTime) maxFaultTime = df;
                if (df > tol.TimeSec)
                {
                    RecordDivergence(0, "FaultInjector", "FaultApplicationTimeSec",
                        $"Fault '{refEval.FaultProofs[fi].FaultId}' applied at {t0:F6}s vs {t1:F6}s.");
                }
            }

            if (refRun is null || curRun is null) continue;

            int minLen = Math.Min(refRun.Trace.Count, curRun.Trace.Count);
            for (int k = 0; k < minLen; k++)
            {
                var a = refRun.Trace[k];
                var b = curRun.Trace[k];

                // 1. Estimated State (Sensors/CDSE)
                if (double.IsFinite(a.EstX) && double.IsFinite(b.EstX))
                {
                    double dEst = Dist3(a.EstX, a.EstY, a.EstZ, b.EstX, b.EstY, b.EstZ);
                    if (dEst > maxEstPos) maxEstPos = dEst;
                    if (dEst > tol.PositionM)
                        RecordDivergence(a.Tick, "SensorFusion/CDSE", "EstimatedPosition", $"tick {a.Tick}: dEst={dEst:E3}m > {tol.PositionM:E1}m");
                }
                else if (double.IsFinite(a.EstX) != double.IsFinite(b.EstX))
                {
                    RecordDivergence(a.Tick, "SensorFusion/CDSE", "EstimatedStateAvailability", $"tick {a.Tick}: finite mismatch");
                }

                // 2. Selected Decision
                if (!string.Equals(a.ControlMode, b.ControlMode, StringComparison.Ordinal) ||
                    !string.Equals(a.ConsumedIntentKind, b.ConsumedIntentKind, StringComparison.Ordinal) ||
                    !string.Equals(a.ConsumedIntentReason, b.ConsumedIntentReason, StringComparison.Ordinal))
                {
                    RecordDivergence(a.Tick, "DecisionEngine", "SelectedDecision",
                        $"tick {a.Tick}: ({a.ControlMode}/{a.ConsumedIntentKind}/{a.ConsumedIntentReason}) vs ({b.ControlMode}/{b.ConsumedIntentKind}/{b.ConsumedIntentReason})");
                }

                // 3. Virtual Actuator Outputs (HydRust)
                double dF = Dist3(a.AchievedFx, a.AchievedFy, a.AchievedFz, b.AchievedFx, b.AchievedFy, b.AchievedFz);
                double dT = Math.Abs(a.AchievedTz - b.AchievedTz);
                if (dF > maxForce) maxForce = dF;
                if (dT > maxTorque) maxTorque = dT;
                if (dF > tol.ForceN)
                    RecordDivergence(a.Tick, "HydRustVirtualActuator", "AchievedForceN", $"tick {a.Tick}: dF={dF:E3}N > {tol.ForceN:E1}N");
                if (dT > tol.TorqueNm)
                    RecordDivergence(a.Tick, "HydRustVirtualActuator", "AchievedTorqueNm", $"tick {a.Tick}: dT={dT:E3}Nm > {tol.TorqueNm:E1}Nm");

                // 4. Physics Position / Velocity / Orientation
                double dPos = Dist3(a.PosX, a.PosY, a.PosZ, b.PosX, b.PosY, b.PosZ);
                double dVel = Dist3(a.VelX, a.VelY, a.VelZ, b.VelX, b.VelY, b.VelZ);
                double dYaw = Math.Abs(Math.IEEERemainder(a.YawDeg - b.YawDeg, 360.0));
                if (dPos > maxPos) maxPos = dPos;
                if (dVel > maxVel) maxVel = dVel;
                if (dYaw > maxOri) maxOri = dYaw;
                if (dPos > tol.PositionM)
                    RecordDivergence(a.Tick, "SimulationPhysics", "PositionM", $"tick {a.Tick}: dPos={dPos:E3}m > {tol.PositionM:E1}m");
                if (dVel > tol.VelocityMps)
                    RecordDivergence(a.Tick, "SimulationPhysics", "VelocityMps", $"tick {a.Tick}: dVel={dVel:E3}m/s > {tol.VelocityMps:E1}m/s");
                if (dYaw > tol.OrientationDeg)
                    RecordDivergence(a.Tick, "SimulationPhysics", "OrientationDeg", $"tick {a.Tick}: dYaw={dYaw:E3}deg > {tol.OrientationDeg:E1}deg");

                // 5. Energy
                double dE = Math.Abs(a.EnergyStepWh - b.EnergyStepWh);
                if (dE > maxEnergy) maxEnergy = dE;
                if (dE > tol.EnergyWh)
                    RecordDivergence(a.Tick, "EnergyAccounting", "EnergyStepWh", $"tick {a.Tick}: dE={dE:E3}Wh > {tol.EnergyWh:E1}Wh");
            }
        }

        bool isDet = terminalSame && tickCountSame && firstDivTick is null;
        string summary = isDet
            ? $"DETERMINISTIC across {evals.Count} runs (seed={refEval.Seed}, ticks={refRun?.TotalTicks}, maxPos={maxPos:E2}m, maxEst={maxEstPos:E2}m, maxF={maxForce:E2}N, maxE={maxEnergy:E2}Wh)."
            : $"NON-DETERMINISTIC: first divergence at tick {firstDivTick} in {firstDivComp}/{firstDivChan} ({firstDivDetail}).";

        return new DeterminismVerificationReport(
            ScenarioId: scenario.ScenarioId,
            VehicleFamily: scenario.VehicleFamily,
            Seed: refEval.Seed,
            Repetitions: evals.Count,
            IsDeterministic: isDet,
            TerminalStateIdentical: terminalSame,
            TickCountIdentical: tickCountSame,
            FirstDivergenceTick: firstDivTick,
            FirstDivergenceComponent: firstDivComp,
            FirstDivergenceChannel: firstDivChan,
            FirstDivergenceDetail: firstDivDetail,
            Tolerances: tol,
            MaxDeltas: new DeterminismMaxDeltas(maxPos, maxEstPos, maxVel, maxOri, maxForce, maxTorque, maxEnergy, maxFaultTime),
            SeparatedNonDeterministicFields: nonDet,
            Summary: summary);
    }

    private static double Dist3(double x1, double y1, double z1, double x2, double y2, double z2) =>
        Math.Sqrt(Math.Pow(x1 - x2, 2) + Math.Pow(y1 - y2, 2) + Math.Pow(z1 - z2, 2));
}
