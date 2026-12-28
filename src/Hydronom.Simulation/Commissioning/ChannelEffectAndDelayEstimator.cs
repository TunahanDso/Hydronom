using System;
using System.Collections.Generic;
using System.Linq;

namespace Hydronom.Simulation.Commissioning;

public sealed record ChannelExcitationTrace(
    string ChannelId,
    double DtSeconds,
    double[] CommandSeries,
    double[] MeasuredAccelSeries,
    double ExpectedSign);

public sealed record ChannelEffectEstimate(
    string ChannelId,
    double EstimatedGain,
    double GainConfidenceRadius,
    int ObservedSign,
    bool ReversedWiringDetected,
    bool WeakResponseDetected,
    double EstimatedDeadband,
    double EstimatedDelaySeconds,
    double UnexplainedResidualRms,
    string? IndistinguishableGroupId);

public sealed record ChannelEffectMatrixReport(
    IReadOnlyList<ChannelEffectEstimate> Channels,
    IReadOnlyList<string> IndistinguishableGroups,
    double MaxUnexplainedResidualRms);

/// <summary>
/// HYD-AC-10: Virtual actuator channel effectiveness, sign, deadband, and transport delay estimator.
/// Correlates applied HydRust channel commands with observed body acceleration/angular rate,
/// detects reversed wiring, weak response, deadband, external disturbance residuals, and groups
/// collinear/indistinguishable channels instead of fabricating unique per-channel gains.
/// </summary>
public sealed class ChannelEffectAndDelayEstimator
{
    public ChannelEffectMatrixReport Estimate(IReadOnlyList<ChannelExcitationTrace> traces)
    {
        ArgumentNullException.ThrowIfNull(traces);
        var estimates = new List<ChannelEffectEstimate>();

        // Detect collinear/common-mode command channels (correlation > 0.995 -> indistinguishable group!)
        var groupMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var groups = new List<string>();
        for (int i = 0; i < traces.Count; i++)
        {
            for (int j = i + 1; j < traces.Count; j++)
            {
                if (traces[i].CommandSeries.Length == traces[j].CommandSeries.Length &&
                    Math.Abs(PearsonCorrelation(traces[i].CommandSeries, traces[j].CommandSeries)) > 0.995)
                {
                    string gid = groupMap.TryGetValue(traces[i].ChannelId, out var existing)
                        ? existing
                        : $"collinear_group_{groups.Count + 1}";
                    if (!groups.Contains(gid)) groups.Add(gid);
                    groupMap[traces[i].ChannelId] = gid;
                    groupMap[traces[j].ChannelId] = gid;
                }
            }
        }

        foreach (var tr in traces)
        {
            int n = Math.Min(tr.CommandSeries.Length, tr.MeasuredAccelSeries.Length);
            if (n < 5)
            {
                estimates.Add(new ChannelEffectEstimate(tr.ChannelId, 0, double.PositiveInfinity, 0, false, true, 0, 0, double.PositiveInfinity,
                    groupMap.GetValueOrDefault(tr.ChannelId)));
                continue;
            }

            // 1. Estimate transport lag via cross-correlation over 0..min(10, n/3) samples
            int maxLag = Math.Min(10, n / 3);
            int bestLag = 0;
            double bestAbsCorr = -1.0;
            for (int lag = 0; lag <= maxLag; lag++)
            {
                double c = Math.Abs(LaggedCorrelation(tr.CommandSeries, tr.MeasuredAccelSeries, lag, n));
                if (c > bestAbsCorr)
                {
                    bestAbsCorr = c;
                    bestLag = lag;
                }
            }

            // 2. Estimate deadband: largest |u| where response stays below 2% of peak response
            double peakResp = tr.MeasuredAccelSeries.Take(n).Max(Math.Abs);
            double deadbandThreshold = Math.Max(1e-4, peakResp * 0.02);
            double maxDeadCmd = 0.0;
            for (int k = bestLag; k < n; k++)
            {
                double u = Math.Abs(tr.CommandSeries[k - bestLag]);
                double y = Math.Abs(tr.MeasuredAccelSeries[k]);
                if (u > 1e-6 && y <= deadbandThreshold && u > maxDeadCmd)
                    maxDeadCmd = u;
            }

            // 3. Ordinary least squares gain y[k] = g * sign(u) * max(0, |u| - deadband)
            double sxx = 0.0, sxy = 0.0;
            int activeCount = 0;
            for (int k = bestLag; k < n; k++)
            {
                double uRaw = tr.CommandSeries[k - bestLag];
                double uEff = Math.Sign(uRaw) * Math.Max(0.0, Math.Abs(uRaw) - maxDeadCmd);
                double y = tr.MeasuredAccelSeries[k];
                sxx += uEff * uEff;
                sxy += uEff * y;
                if (Math.Abs(uEff) > 1e-6) activeCount++;
            }

            double gain = sxx > 1e-9 ? sxy / sxx : 0.0;
            double sse = 0.0;
            for (int k = bestLag; k < n; k++)
            {
                double uRaw = tr.CommandSeries[k - bestLag];
                double uEff = Math.Sign(uRaw) * Math.Max(0.0, Math.Abs(uRaw) - maxDeadCmd);
                double err = tr.MeasuredAccelSeries[k] - gain * uEff;
                sse += err * err;
            }

            int dof = Math.Max(1, (n - bestLag) - 1);
            double residualRms = Math.Sqrt(sse / dof);
            double seGain = sxx > 1e-9 ? residualRms / Math.Sqrt(sxx) : double.PositiveInfinity;
            int sign = Math.Abs(gain) < 1e-4 ? 0 : (gain > 0 ? 1 : -1);
            bool reversed = sign != 0 && Math.Sign(tr.ExpectedSign) != 0 && sign != Math.Sign(tr.ExpectedSign);
            bool weak = Math.Abs(gain) < 0.05 || activeCount < 3;

            estimates.Add(new ChannelEffectEstimate(
                ChannelId: tr.ChannelId,
                EstimatedGain: gain,
                GainConfidenceRadius: 1.96 * seGain,
                ObservedSign: sign,
                ReversedWiringDetected: reversed,
                WeakResponseDetected: weak,
                EstimatedDeadband: maxDeadCmd,
                EstimatedDelaySeconds: bestLag * tr.DtSeconds,
                UnexplainedResidualRms: residualRms,
                IndistinguishableGroupId: groupMap.GetValueOrDefault(tr.ChannelId)));
        }

        double maxRes = estimates.Count > 0 ? estimates.Max(e => e.UnexplainedResidualRms) : 0.0;
        return new ChannelEffectMatrixReport(estimates, groups, maxRes);
    }

    private static double LaggedCorrelation(double[] u, double[] y, int lag, int n)
    {
        int len = n - lag;
        if (len < 3) return 0.0;
        double mu = 0, my = 0;
        for (int k = 0; k < len; k++) { mu += u[k]; my += y[k + lag]; }
        mu /= len; my /= len;
        double num = 0, du = 0, dy = 0;
        for (int k = 0; k < len; k++)
        {
            double a = u[k] - mu, b = y[k + lag] - my;
            num += a * b; du += a * a; dy += b * b;
        }
        return (du > 1e-12 && dy > 1e-12) ? num / Math.Sqrt(du * dy) : 0.0;
    }

    private static double PearsonCorrelation(double[] a, double[] b) => LaggedCorrelation(a, b, 0, Math.Min(a.Length, b.Length));
}
