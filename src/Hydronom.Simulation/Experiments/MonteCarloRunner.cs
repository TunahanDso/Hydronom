using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace Hydronom.Simulation.Experiments;

public sealed record MonteCarloExperimentConfig(
    string ExperimentId,
    ulong BaseSeed,
    int TrialCount,
    double MaxWindSpeedMps = 8.0,
    double MaxCurrentSpeedMps = 1.5,
    double MinSensorNoiseScale = 0.5,
    double MaxSensorNoiseScale = 2.0,
    int MaxDegreeOfParallelism = 4)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(ExperimentId))
            throw new ArgumentException("ExperimentId is required.", nameof(ExperimentId));
        if (TrialCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(TrialCount), "TrialCount must be positive.");
        if (!double.IsFinite(MaxWindSpeedMps) || MaxWindSpeedMps < 0.0)
            throw new ArgumentOutOfRangeException(nameof(MaxWindSpeedMps), "MaxWindSpeedMps must be finite and non-negative.");
        if (!double.IsFinite(MaxCurrentSpeedMps) || MaxCurrentSpeedMps < 0.0)
            throw new ArgumentOutOfRangeException(nameof(MaxCurrentSpeedMps), "MaxCurrentSpeedMps must be finite and non-negative.");
        if (!double.IsFinite(MinSensorNoiseScale) || !double.IsFinite(MaxSensorNoiseScale) ||
            MinSensorNoiseScale < 0.0 || MaxSensorNoiseScale < MinSensorNoiseScale)
            throw new ArgumentOutOfRangeException(nameof(MinSensorNoiseScale), "Sensor noise scale bounds are invalid.");
        if (MaxDegreeOfParallelism <= 0)
            throw new ArgumentOutOfRangeException(nameof(MaxDegreeOfParallelism), "MaxDegreeOfParallelism must be positive.");
    }
}

public sealed record MonteCarloTrialSpec(
    int TrialIndex,
    ulong TrialSeed,
    double WindSpeedMps,
    double WindDirectionRad,
    double CurrentSpeedMps,
    double CurrentDirectionRad,
    double SensorNoiseScale);

public sealed record MonteCarloTrialOutcome(
    int TrialIndex,
    ulong TrialSeed,
    bool Succeeded,
    bool CollisionOccurred,
    int ContactEventCount,
    double MinObstacleClearanceM,
    double RmsPathErrorM,
    double EnergyConsumedWh,
    double ElapsedSimSec,
    string Reason)
{
    public void Validate()
    {
        if (TrialIndex < 0)
            throw new ArgumentOutOfRangeException(nameof(TrialIndex), "TrialIndex must be non-negative.");
        if (ContactEventCount < 0)
            throw new ArgumentOutOfRangeException(nameof(ContactEventCount), "ContactEventCount must be non-negative.");
        if (!double.IsFinite(MinObstacleClearanceM))
            throw new ArgumentOutOfRangeException(nameof(MinObstacleClearanceM), "MinObstacleClearanceM must be finite.");
        if (!double.IsFinite(RmsPathErrorM) || RmsPathErrorM < 0.0)
            throw new ArgumentOutOfRangeException(nameof(RmsPathErrorM), "RmsPathErrorM must be finite and non-negative.");
        if (!double.IsFinite(EnergyConsumedWh) || EnergyConsumedWh < 0.0)
            throw new ArgumentOutOfRangeException(nameof(EnergyConsumedWh), "EnergyConsumedWh must be finite and non-negative.");
        if (!double.IsFinite(ElapsedSimSec) || ElapsedSimSec < 0.0)
            throw new ArgumentOutOfRangeException(nameof(ElapsedSimSec), "ElapsedSimSec must be finite and non-negative.");
    }
}

public sealed record MonteCarloSummaryReport(
    string ExperimentId,
    ulong BaseSeed,
    int TrialCount,
    int SucceededCount,
    int CollisionTrialCount,
    double SuccessRate,
    double WorstMinClearanceM,
    double MeanMinClearanceM,
    double MeanRmsPathErrorM,
    double P95RmsPathErrorM,
    double MeanEnergyConsumedWh,
    IReadOnlyList<MonteCarloTrialOutcome> Trials,
    string ReportDigestSha256)
{
    public string ToJson() =>
        JsonSerializer.Serialize(this, new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });

    public string ToMarkdown()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Monte Carlo Experiment Summary — `{ExperimentId}`");
        sb.AppendLine();
        sb.AppendLine($"- **Base Seed:** `{BaseSeed}`");
        sb.AppendLine($"- **Trials:** `{TrialCount}` (`Succeeded={SucceededCount}`, `Collisions={CollisionTrialCount}`, `SuccessRate={SuccessRate:P1}`)");
        sb.AppendLine($"- **Min Obstacle Clearance (Worst / Mean):** `{WorstMinClearanceM:F3} m` / `{MeanMinClearanceM:F3} m`");
        sb.AppendLine($"- **RMS Path Error (Mean / P95):** `{MeanRmsPathErrorM:F3} m` / `{P95RmsPathErrorM:F3} m`");
        sb.AppendLine($"- **Mean Energy Consumed:** `{MeanEnergyConsumedWh:F3} Wh`");
        sb.AppendLine($"- **Canonical SHA-256 Digest:** `{ReportDigestSha256}`");
        return sb.ToString();
    }
}

/// <summary>
/// Parallel, strictly deterministic Monte Carlo simulation experiment runner (HYD-F06-05).
/// Produces thread-count-invariant trial perturbations and canonical SHA-256 summary reports.
/// </summary>
public static class MonteCarloRunner
{
    public static MonteCarloTrialSpec GenerateTrialSpec(MonteCarloExperimentConfig config, int trialIndex)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.Validate();
        if (trialIndex < 0 || trialIndex >= config.TrialCount)
            throw new ArgumentOutOfRangeException(nameof(trialIndex));

        ulong trialSeed = DeriveHashU64(config.BaseSeed, trialIndex, 0);
        double uWind = HashToUnitInterval(config.BaseSeed, trialIndex, 1);
        double uWindDir = HashToUnitInterval(config.BaseSeed, trialIndex, 2);
        double uCurr = HashToUnitInterval(config.BaseSeed, trialIndex, 3);
        double uCurrDir = HashToUnitInterval(config.BaseSeed, trialIndex, 4);
        double uNoise = HashToUnitInterval(config.BaseSeed, trialIndex, 5);

        return new MonteCarloTrialSpec(
            TrialIndex: trialIndex,
            TrialSeed: trialSeed,
            WindSpeedMps: uWind * config.MaxWindSpeedMps,
            WindDirectionRad: uWindDir * 2.0 * Math.PI,
            CurrentSpeedMps: uCurr * config.MaxCurrentSpeedMps,
            CurrentDirectionRad: uCurrDir * 2.0 * Math.PI,
            SensorNoiseScale: config.MinSensorNoiseScale + uNoise * (config.MaxSensorNoiseScale - config.MinSensorNoiseScale));
    }

    public static MonteCarloSummaryReport Run(
        MonteCarloExperimentConfig config,
        Func<MonteCarloTrialSpec, MonteCarloTrialOutcome> trialExecutor)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(trialExecutor);
        config.Validate();

        var specs = new MonteCarloTrialSpec[config.TrialCount];
        for (int i = 0; i < config.TrialCount; i++)
            specs[i] = GenerateTrialSpec(config, i);

        var outcomes = new MonteCarloTrialOutcome[config.TrialCount];
        var options = new ParallelOptions { MaxDegreeOfParallelism = config.MaxDegreeOfParallelism };

        Parallel.For(0, config.TrialCount, options, i =>
        {
            var outcome = trialExecutor(specs[i])
                ?? throw new InvalidOperationException($"Trial executor returned null for trial {i}.");
            if (outcome.TrialIndex != i || outcome.TrialSeed != specs[i].TrialSeed)
                throw new InvalidOperationException($"Trial outcome identity mismatch at index {i}.");
            outcome.Validate();
            outcomes[i] = outcome;
        });

        int succeeded = outcomes.Count(o => o.Succeeded);
        int collisions = outcomes.Count(o => o.CollisionOccurred);
        double successRate = (double)succeeded / outcomes.Length;
        double worstClearance = outcomes.Min(o => o.MinObstacleClearanceM);
        double meanClearance = outcomes.Average(o => o.MinObstacleClearanceM);
        double meanRms = outcomes.Average(o => o.RmsPathErrorM);
        double meanEnergy = outcomes.Average(o => o.EnergyConsumedWh);

        var sortedRms = outcomes.Select(o => o.RmsPathErrorM).OrderBy(v => v).ToArray();
        int p95Idx = Math.Clamp((int)Math.Ceiling(0.95 * sortedRms.Length) - 1, 0, sortedRms.Length - 1);
        double p95Rms = sortedRms[p95Idx];

        var draft = new MonteCarloSummaryReport(
            ExperimentId: config.ExperimentId.Trim(),
            BaseSeed: config.BaseSeed,
            TrialCount: config.TrialCount,
            SucceededCount: succeeded,
            CollisionTrialCount: collisions,
            SuccessRate: successRate,
            WorstMinClearanceM: worstClearance,
            MeanMinClearanceM: meanClearance,
            MeanRmsPathErrorM: meanRms,
            P95RmsPathErrorM: p95Rms,
            MeanEnergyConsumedWh: meanEnergy,
            Trials: outcomes,
            ReportDigestSha256: string.Empty);

        string canonical = JsonSerializer.Serialize(draft, new JsonSerializerOptions
        {
            WriteIndented = false,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });
        string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
        return draft with { ReportDigestSha256 = digest };
    }

    private static ulong DeriveHashU64(ulong baseSeed, int trialIndex, int streamId)
    {
        Span<byte> buf = stackalloc byte[16];
        BinaryPrimitives.WriteUInt64LittleEndian(buf.Slice(0, 8), baseSeed);
        BinaryPrimitives.WriteInt32LittleEndian(buf.Slice(8, 4), trialIndex);
        BinaryPrimitives.WriteInt32LittleEndian(buf.Slice(12, 4), streamId);
        byte[] hash = SHA256.HashData(buf);
        return BinaryPrimitives.ReadUInt64LittleEndian(hash.AsSpan(0, 8));
    }

    private static double HashToUnitInterval(ulong baseSeed, int trialIndex, int streamId)
    {
        ulong v = DeriveHashU64(baseSeed, trialIndex, streamId) >> 11; // 53 bits for exact IEEE-754 double mantissa
        return v * (1.0 / (1UL << 53));
    }
}
