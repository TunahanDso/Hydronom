using System;
using System.Collections.Generic;
using System.Linq;

namespace Hydronom.Simulation.Commissioning;

public sealed record ControllerTuningSchemaBounds(
    string AxisName,
    double MinKp, double MaxKp,
    double MinKd, double MaxKd,
    double MinKi, double MaxKi,
    double MaxAllowedOvershootPct,
    double MaxAllowedSaturationRatio);

public sealed record ControllerTuningCandidate(
    string CandidateId,
    double Kp,
    double Kd,
    double Ki);

public sealed record TuningEvaluationMetrics(
    string CandidateId,
    bool WithinDeclaredBounds,
    bool AcceptedAsProposal,
    bool PhysicalAutoWritePermitted,
    double OvershootPct,
    double SettlingTimeSeconds,
    double TrackingRmse,
    double EnergyWh,
    double SaturationRatio,
    string Reason);

/// <summary>
/// HYD-AC-18: SIL-only controller tuning candidate evaluator.
/// Evaluates HydRust-declared tunable gain schemas inside strict safety bounds against closed-loop
/// overshoot, settling time, tracking RMSE, energy, and saturation. NEVER writes to physical hardware!
/// </summary>
public sealed class ControlTuningCandidateEvaluator
{
    public IReadOnlyList<TuningEvaluationMetrics> EvaluateCandidates(
        ControllerTuningSchemaBounds bounds,
        ControllerTuningCandidate baseline,
        IReadOnlyList<ControllerTuningCandidate> candidates,
        double plantInertia = 4.0,
        double plantDamping = 1.2,
        double maxActuatorTorqueNm = 8.0)
    {
        ArgumentNullException.ThrowIfNull(bounds);
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(candidates);

        var basePerf = SimulateStepResponse(baseline, plantInertia, plantDamping, maxActuatorTorqueNm);
        var results = new List<TuningEvaluationMetrics>(candidates.Count);

        foreach (var cand in candidates)
        {
            bool inBounds =
                double.IsFinite(cand.Kp) && cand.Kp >= bounds.MinKp && cand.Kp <= bounds.MaxKp &&
                double.IsFinite(cand.Kd) && cand.Kd >= bounds.MinKd && cand.Kd <= bounds.MaxKd &&
                double.IsFinite(cand.Ki) && cand.Ki >= bounds.MinKi && cand.Ki <= bounds.MaxKi;

            if (!inBounds)
            {
                results.Add(new TuningEvaluationMetrics(
                    cand.CandidateId, WithinDeclaredBounds: false, AcceptedAsProposal: false,
                    PhysicalAutoWritePermitted: false, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN,
                    "REJECTED_OUTSIDE_HYDRUST_DECLARED_BOUNDS"));
                continue;
            }

            var perf = SimulateStepResponse(cand, plantInertia, plantDamping, maxActuatorTorqueNm);
            bool safeOvershoot = perf.OvershootPct <= bounds.MaxAllowedOvershootPct;
            bool safeSat = perf.SaturationRatio <= bounds.MaxAllowedSaturationRatio;
            bool improvesTracking = perf.TrackingRmse < basePerf.TrackingRmse * 0.98 &&
                                    perf.SettlingTimeSeconds <= basePerf.SettlingTimeSeconds * 1.05;

            bool accepted = safeOvershoot && safeSat && improvesTracking;
            string reason = !safeOvershoot ? $"REJECTED_OVERSHOOT:{perf.OvershootPct:F1}%"
                : (!safeSat ? $"REJECTED_SATURATION:{perf.SaturationRatio:P0}"
                    : (!improvesTracking ? "REJECTED_NO_TRACKING_IMPROVEMENT_OVER_BASELINE"
                        : "ACCEPTED_SIL_PROPOSAL_OPERATOR_APPROVAL_REQUIRED"));

            results.Add(new TuningEvaluationMetrics(
                cand.CandidateId, WithinDeclaredBounds: true, AcceptedAsProposal: accepted,
                PhysicalAutoWritePermitted: false, // STRICT HYD-AC-18 invariant!
                perf.OvershootPct, perf.SettlingTimeSeconds, perf.TrackingRmse, perf.EnergyWh, perf.SaturationRatio,
                reason));
        }

        return results;
    }

    private static (double OvershootPct, double SettlingTimeSeconds, double TrackingRmse, double EnergyWh, double SaturationRatio)
        SimulateStepResponse(ControllerTuningCandidate c, double inertia, double damping, double maxTorque)
    {
        const double target = 1.0; // 1 rad step
        const double dt = 0.02;
        const int steps = 400; // 8 s
        double pos = 0.0, vel = 0.0, integ = 0.0;
        double peak = 0.0, sse = 0.0, energy = 0.0;
        int satSteps = 0;
        double lastUnsettledTime = 0.0;

        for (int k = 0; k < steps; k++)
        {
            double err = target - pos;
            integ = Math.Clamp(integ + err * dt, -2.0, 2.0);
            double uRaw = c.Kp * err - c.Kd * vel + c.Ki * integ;
            double u = Math.Clamp(uRaw, -maxTorque, maxTorque);
            if (Math.Abs(uRaw) > maxTorque + 1e-6) satSteps++;

            double acc = (u - damping * vel) / Math.Max(0.1, inertia);
            vel += acc * dt;
            pos += vel * dt;

            if (pos > peak) peak = pos;
            sse += err * err;
            energy += Math.Abs(u) * 5.0 * dt / 3600.0;
            if (Math.Abs(err) > 0.05) lastUnsettledTime = (k + 1) * dt;
        }

        double overshootPct = Math.Max(0.0, (peak - target) / target * 100.0);
        return (overshootPct, lastUnsettledTime, Math.Sqrt(sse / steps), energy, (double)satSteps / steps);
    }
}
