using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

using Hydronom.Core.Domain;
using Hydronom.Simulation.Environment;

namespace Hydronom.Simulation.Experiments;

public sealed record MonteCarloResourceEstimate(
    int TrialCount,
    double SimulatedSecondsPerTrial,
    double TimeStepSec,
    long TotalSimulationSteps,
    double EstimatedWallSeconds,
    double EstimatedDiskMegabytes,
    string BasisNote);

public sealed record MonteCarloExperimentConfig(
    string ExperimentId,
    ulong BaseSeed,
    int TrialCount,
    double MaxWindSpeedMps = 8.0,
    double MaxCurrentSpeedMps = 1.5,
    double MinSensorNoiseScale = 0.5,
    double MaxSensorNoiseScale = 2.0,
    int MaxDegreeOfParallelism = 4,
    double MaxWaveSignificantHeightM = 0.0,
    double MinWavePeakPeriodSec = 4.0,
    double MaxWavePeakPeriodSec = 8.0,
    double MinTerrainFrictionScale = 1.0,
    double MaxTerrainFrictionScale = 1.0,
    double MinMassScale = 1.0,
    double MaxMassScale = 1.0,
    double MinActuatorEfficiencyScale = 1.0,
    double MaxActuatorEfficiencyScale = 1.0,
    double MaxTurbulenceIntensityMps = 0.0)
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
        if (!double.IsFinite(MaxWaveSignificantHeightM) || MaxWaveSignificantHeightM < 0.0)
            throw new ArgumentOutOfRangeException(nameof(MaxWaveSignificantHeightM));
        if (!double.IsFinite(MinWavePeakPeriodSec) || !double.IsFinite(MaxWavePeakPeriodSec) || MinWavePeakPeriodSec <= 0.0 || MaxWavePeakPeriodSec < MinWavePeakPeriodSec)
            throw new ArgumentOutOfRangeException(nameof(MinWavePeakPeriodSec));
        if (!double.IsFinite(MinTerrainFrictionScale) || !double.IsFinite(MaxTerrainFrictionScale) || MinTerrainFrictionScale <= 0.0 || MaxTerrainFrictionScale < MinTerrainFrictionScale)
            throw new ArgumentOutOfRangeException(nameof(MinTerrainFrictionScale));
        if (!double.IsFinite(MinMassScale) || !double.IsFinite(MaxMassScale) || MinMassScale <= 0.0 || MaxMassScale < MinMassScale)
            throw new ArgumentOutOfRangeException(nameof(MinMassScale));
        if (!double.IsFinite(MinActuatorEfficiencyScale) || !double.IsFinite(MaxActuatorEfficiencyScale) || MinActuatorEfficiencyScale <= 0.0 || MaxActuatorEfficiencyScale < MinActuatorEfficiencyScale)
            throw new ArgumentOutOfRangeException(nameof(MinActuatorEfficiencyScale));
        if (!double.IsFinite(MaxTurbulenceIntensityMps) || MaxTurbulenceIntensityMps < 0.0)
            throw new ArgumentOutOfRangeException(nameof(MaxTurbulenceIntensityMps));
    }
}

public sealed record MonteCarloTrialSpec(
    int TrialIndex,
    ulong TrialSeed,
    double WindSpeedMps,
    double WindDirectionRad,
    double CurrentSpeedMps,
    double CurrentDirectionRad,
    double SensorNoiseScale,
    double WaveSignificantHeightM = 0.0,
    double WavePeakPeriodSec = 5.0,
    double WaveDirectionRad = 0.0,
    double TerrainFrictionScale = 1.0,
    double MassScale = 1.0,
    double ActuatorEfficiencyScale = 1.0,
    double TurbulenceIntensityMps = 0.0);

public sealed record MonteCarloEnvironmentVariation(
    MonteCarloTrialSpec Spec,
    OceanEnvironmentField Ocean,
    DynamicAtmosphereField Atmosphere,
    ITerrainHeightField Terrain);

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
        double uWaveH = HashToUnitInterval(config.BaseSeed, trialIndex, 6);
        double uWaveTp = HashToUnitInterval(config.BaseSeed, trialIndex, 7);
        double uWaveDir = HashToUnitInterval(config.BaseSeed, trialIndex, 8);
        double uFric = HashToUnitInterval(config.BaseSeed, trialIndex, 9);
        double uMass = HashToUnitInterval(config.BaseSeed, trialIndex, 10);
        double uAct = HashToUnitInterval(config.BaseSeed, trialIndex, 11);
        double uTurb = HashToUnitInterval(config.BaseSeed, trialIndex, 12);

        return new MonteCarloTrialSpec(
            TrialIndex: trialIndex,
            TrialSeed: trialSeed,
            WindSpeedMps: uWind * config.MaxWindSpeedMps,
            WindDirectionRad: uWindDir * 2.0 * Math.PI,
            CurrentSpeedMps: uCurr * config.MaxCurrentSpeedMps,
            CurrentDirectionRad: uCurrDir * 2.0 * Math.PI,
            SensorNoiseScale: config.MinSensorNoiseScale + uNoise * (config.MaxSensorNoiseScale - config.MinSensorNoiseScale),
            WaveSignificantHeightM: uWaveH * config.MaxWaveSignificantHeightM,
            WavePeakPeriodSec: config.MinWavePeakPeriodSec + uWaveTp * (config.MaxWavePeakPeriodSec - config.MinWavePeakPeriodSec),
            WaveDirectionRad: uWaveDir * 2.0 * Math.PI,
            TerrainFrictionScale: config.MinTerrainFrictionScale + uFric * (config.MaxTerrainFrictionScale - config.MinTerrainFrictionScale),
            MassScale: config.MinMassScale + uMass * (config.MaxMassScale - config.MinMassScale),
            ActuatorEfficiencyScale: config.MinActuatorEfficiencyScale + uAct * (config.MaxActuatorEfficiencyScale - config.MinActuatorEfficiencyScale),
            TurbulenceIntensityMps: uTurb * config.MaxTurbulenceIntensityMps);
    }

    /// <summary>
    /// Materializes concrete deterministic marine, atmospheric, and terrain environment models
    /// from a <see cref="MonteCarloTrialSpec"/> while storing every perturbation parameter and seed.
    /// </summary>
    public static MonteCarloEnvironmentVariation MaterializeEnvironmentVariation(
        MonteCarloTrialSpec spec,
        double baseTerrainFriction = 0.80,
        double baseTerrainRollingCoeff = 0.02,
        int waveComponents = 8)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var windWorld = new Vec3(
            spec.WindSpeedMps * Math.Cos(spec.WindDirectionRad),
            spec.WindSpeedMps * Math.Sin(spec.WindDirectionRad),
            0.0);
        var currentWorld = new Vec3(
            spec.CurrentSpeedMps * Math.Cos(spec.CurrentDirectionRad),
            spec.CurrentSpeedMps * Math.Sin(spec.CurrentDirectionRad),
            0.0);
        var waves = spec.WaveSignificantHeightM > 1e-6
            ? WaveSpectrumFactory.CreateIrregularPiersonMoskowitz(
                spec.WaveSignificantHeightM,
                spec.WavePeakPeriodSec,
                spec.WaveDirectionRad,
                componentCount: waveComponents,
                seed: spec.TrialSeed)
            : Array.Empty<WaveComponent>();

        var ocean = new OceanEnvironmentField(
            uniformCurrentWorldMps: currentWorld,
            surfaceWindWorldMps: windWorld,
            waveComponents: waves);

        var atmosphere = new DynamicAtmosphereField(
            baseWindWorldMps: windWorld,
            turbulenceIntensityMps: spec.TurbulenceIntensityMps,
            turbulenceSeed: spec.TrialSeed);

        var terrain = new FlatTerrainHeightField(
            heightM: 0.0,
            frictionCoefficient: Math.Clamp(baseTerrainFriction * spec.TerrainFrictionScale, 0.05, 1.5),
            rollingResistanceCoefficient: baseTerrainRollingCoeff);

        return new MonteCarloEnvironmentVariation(spec, ocean, atmosphere, terrain);
    }

    /// <summary>
    /// Estimates wall-clock execution time and disk footprint for a planned Monte Carlo campaign
    /// from pilot trial measurements before launching expensive multi-hundred-trial runs.
    /// </summary>
    public static MonteCarloResourceEstimate EstimateCampaignResources(
        int targetTrialCount,
        double simulatedSecondsPerTrial,
        double timeStepSec,
        double measuredWallMsPerTrial,
        long measuredBytesPerTrial,
        int maxDegreeOfParallelism = 4)
    {
        if (targetTrialCount <= 0) throw new ArgumentOutOfRangeException(nameof(targetTrialCount));
        if (!double.IsFinite(simulatedSecondsPerTrial) || simulatedSecondsPerTrial <= 0.0) throw new ArgumentOutOfRangeException(nameof(simulatedSecondsPerTrial));
        if (!double.IsFinite(timeStepSec) || timeStepSec <= 0.0) throw new ArgumentOutOfRangeException(nameof(timeStepSec));
        if (!double.IsFinite(measuredWallMsPerTrial) || measuredWallMsPerTrial < 0.0) throw new ArgumentOutOfRangeException(nameof(measuredWallMsPerTrial));
        if (measuredBytesPerTrial < 0) throw new ArgumentOutOfRangeException(nameof(measuredBytesPerTrial));
        if (maxDegreeOfParallelism <= 0) throw new ArgumentOutOfRangeException(nameof(maxDegreeOfParallelism));

        long stepsPerTrial = (long)Math.Ceiling(simulatedSecondsPerTrial / timeStepSec);
        long totalSteps = stepsPerTrial * targetTrialCount;
        double estWallSec = (measuredWallMsPerTrial * targetTrialCount) / (1000.0 * Math.Min(maxDegreeOfParallelism, targetTrialCount));
        double estDiskMb = (measuredBytesPerTrial * (double)targetTrialCount) / (1024.0 * 1024.0);

        return new MonteCarloResourceEstimate(
            TrialCount: targetTrialCount,
            SimulatedSecondsPerTrial: simulatedSecondsPerTrial,
            TimeStepSec: timeStepSec,
            TotalSimulationSteps: totalSteps,
            EstimatedWallSeconds: estWallSec,
            EstimatedDiskMegabytes: estDiskMb,
            BasisNote: $"Extrapolated from pilot measurement ({measuredWallMsPerTrial:F2} ms/trial, {measuredBytesPerTrial} B/trial, parallelism={maxDegreeOfParallelism}).");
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
