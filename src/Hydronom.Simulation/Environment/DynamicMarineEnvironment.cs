using System;
using System.Collections.Generic;
using Hydronom.Core.Domain;
using Hydronom.Simulation.Dynamics;

namespace Hydronom.Simulation.Environment;

/// <summary>
/// Water-depth wave regime classification based on dimensionless relative depth <c>k * h</c>.
/// </summary>
public enum WaveDepthRegime
{
    DeepWater = 0,
    IntermediateDepth = 1,
    ShallowWater = 2
}

/// <summary>
/// Explicit model-scope validity flags for marine hydrodynamic environment evaluations.
/// Never silently hides breaking waves, extreme surf zones, or unvalidated regimes.
/// </summary>
[Flags]
public enum MarineModelValidityFlags
{
    Valid = 0,
    OutOfScopeWaveSteepnessBreaking = 1 << 0,
    OutOfScopeShallowSurfBreaking = 1 << 1,
    OutOfScopeNegativeDepthAboveSeabed = 1 << 2,
    UnvalidatedRepresentativeSpectrum = 1 << 3
}

/// <summary>
/// Depth-dependent physical seawater/freshwater column properties at <c>(worldPosition, simTimeSec)</c>.
/// </summary>
public readonly record struct MarineColumnSample(
    double DepthBelowSurfaceM,
    double? WaterDepthTotalM,
    double DensityKgM3,
    double TemperatureC,
    double DynamicViscosityPaS,
    double KinematicViscosityM2PerS,
    double HydrostaticPressureKPa,
    double OpticalVisibilityM,
    WaveDepthRegime DepthRegime,
    MarineModelValidityFlags ValidityFlags);

/// <summary>
/// Deterministic spatially and temporally varying 3D water current field contract.
/// Must be a pure function of <c>(worldPositionM, simulationTimeSec)</c> for RK4 order preservation.
/// </summary>
public interface IWaterCurrentField
{
    string Name { get; }
    Vec3 EvaluateWorldVelocityMps(Vec3 worldPositionM, double simulationTimeSec);
}

/// <summary>
/// Deterministic spatially and temporally varying water current field combining:
/// - Mean base current with optional time-varying linear ramp/oscillation
/// - Optional exponential vertical depth shear
/// - Optional horizontal spatial shear gradient
/// - Optional coherent mesoscale vortex/eddy perturbation (divergence-free 2D Lamb-Oseen eddy)
/// </summary>
public sealed class DynamicWaterCurrentField : IWaterCurrentField
{
    public DynamicWaterCurrentField(
        Vec3 baseCurrentWorldMps = default,
        Vec3 currentTimeRateMpsPerSec = default,
        double maxRampDurationSec = 0.0,
        double depthDecayPerMeter = 0.0,
        double horizontalShearDuDyPerSec = 0.0,
        Vec3 eddyCenterWorldM = default,
        double eddyCoreRadiusM = 0.0,
        double eddyPeakTangentialSpeedMps = 0.0,
        double tidalAmplitudeMps = 0.0,
        double tidalPeriodSec = 44_712.0,
        double tidalDirectionRad = 0.0)
    {
        if (!IsFiniteVec(baseCurrentWorldMps) || !IsFiniteVec(currentTimeRateMpsPerSec) || !IsFiniteVec(eddyCenterWorldM))
            throw new ArgumentException("Current field vectors must be finite.");
        if (!double.IsFinite(maxRampDurationSec) || maxRampDurationSec < 0.0)
            throw new ArgumentOutOfRangeException(nameof(maxRampDurationSec));
        if (!double.IsFinite(depthDecayPerMeter) || depthDecayPerMeter < 0.0)
            throw new ArgumentOutOfRangeException(nameof(depthDecayPerMeter));
        if (!double.IsFinite(horizontalShearDuDyPerSec))
            throw new ArgumentOutOfRangeException(nameof(horizontalShearDuDyPerSec));
        if (!double.IsFinite(eddyCoreRadiusM) || eddyCoreRadiusM < 0.0)
            throw new ArgumentOutOfRangeException(nameof(eddyCoreRadiusM));
        if (!double.IsFinite(eddyPeakTangentialSpeedMps))
            throw new ArgumentOutOfRangeException(nameof(eddyPeakTangentialSpeedMps));
        if (!double.IsFinite(tidalAmplitudeMps) || tidalAmplitudeMps < 0.0)
            throw new ArgumentOutOfRangeException(nameof(tidalAmplitudeMps));
        if (!double.IsFinite(tidalPeriodSec) || tidalPeriodSec <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(tidalPeriodSec));
        if (!double.IsFinite(tidalDirectionRad))
            throw new ArgumentOutOfRangeException(nameof(tidalDirectionRad));

        BaseCurrentWorldMps = baseCurrentWorldMps;
        CurrentTimeRateMpsPerSec = currentTimeRateMpsPerSec;
        MaxRampDurationSec = maxRampDurationSec;
        DepthDecayPerMeter = depthDecayPerMeter;
        HorizontalShearDuDyPerSec = horizontalShearDuDyPerSec;
        EddyCenterWorldM = eddyCenterWorldM;
        EddyCoreRadiusM = eddyCoreRadiusM;
        EddyPeakTangentialSpeedMps = eddyPeakTangentialSpeedMps;
        TidalAmplitudeMps = tidalAmplitudeMps;
        TidalPeriodSec = tidalPeriodSec;
        TidalDirectionRad = tidalDirectionRad;
    }

    public string Name => "DynamicWaterCurrentField";
    public Vec3 BaseCurrentWorldMps { get; }
    public Vec3 CurrentTimeRateMpsPerSec { get; }
    public double MaxRampDurationSec { get; }
    public double DepthDecayPerMeter { get; }
    public double HorizontalShearDuDyPerSec { get; }
    public Vec3 EddyCenterWorldM { get; }
    public double EddyCoreRadiusM { get; }
    public double EddyPeakTangentialSpeedMps { get; }
    public double TidalAmplitudeMps { get; }
    public double TidalPeriodSec { get; }
    public double TidalDirectionRad { get; }

    public Vec3 EvaluateWorldVelocityMps(Vec3 worldPositionM, double simulationTimeSec)
    {
        if (!IsFiniteVec(worldPositionM) || !double.IsFinite(simulationTimeSec))
            throw new ArgumentOutOfRangeException(nameof(worldPositionM), "Evaluation coordinates and time must be finite.");

        double tClamped = MaxRampDurationSec > 0.0
            ? Math.Clamp(simulationTimeSec, 0.0, MaxRampDurationSec)
            : Math.Max(0.0, simulationTimeSec);

        var v = BaseCurrentWorldMps + (CurrentTimeRateMpsPerSec * tClamped);

        if (TidalAmplitudeMps > 0.0)
        {
            double tidalSpeed = TidalAmplitudeMps * Math.Sin((2.0 * Math.PI * simulationTimeSec) / TidalPeriodSec);
            v += new Vec3(tidalSpeed * Math.Cos(TidalDirectionRad), tidalSpeed * Math.Sin(TidalDirectionRad), 0.0);
        }

        if (Math.Abs(HorizontalShearDuDyPerSec) > 1e-12)
        {
            v += new Vec3(HorizontalShearDuDyPerSec * worldPositionM.Y, 0.0, 0.0);
        }

        // Divergence-free 2D Lamb-Oseen Gaussian vortex: v_theta(r) = v_peak * (r/R) * exp(0.5 * (1 - (r/R)^2))
        if (EddyCoreRadiusM > 1e-6 && Math.Abs(EddyPeakTangentialSpeedMps) > 1e-12)
        {
            double dx = worldPositionM.X - EddyCenterWorldM.X;
            double dy = worldPositionM.Y - EddyCenterWorldM.Y;
            double r = Math.Sqrt(dx * dx + dy * dy);
            if (r > 1e-9)
            {
                double rho = r / EddyCoreRadiusM;
                double vTheta = EddyPeakTangentialSpeedMps * rho * Math.Exp(0.5 * (1.0 - rho * rho));
                v += new Vec3(-vTheta * (dy / r), vTheta * (dx / r), 0.0);
            }
        }

        if (DepthDecayPerMeter > 0.0 && worldPositionM.Z < 0.0)
        {
            double depth = -worldPositionM.Z;
            v *= Math.Exp(-DepthDecayPerMeter * depth);
        }

        return v;
    }

    private static bool IsFiniteVec(Vec3 v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);
}

/// <summary>
/// Deterministic kinematic or current-drifting moving environmental object (floating buoy,
/// drifting debris, surface vessel obstacle) evaluated purely as a function of simulation time.
/// </summary>
public sealed record MovingEnvironmentObject(
    string ObjectId,
    string Kind,
    Vec3 InitialPositionWorldM,
    Vec3 ConstantVelocityWorldMps,
    double BoundingRadiusM,
    double SpawnTimeSec = 0.0,
    double? DespawnTimeSec = null,
    bool DriftsWithWaterCurrent = false)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(ObjectId))
            throw new ArgumentException("ObjectId is required.", nameof(ObjectId));
        if (!double.IsFinite(BoundingRadiusM) || BoundingRadiusM <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(BoundingRadiusM));
        if (!double.IsFinite(SpawnTimeSec) || SpawnTimeSec < 0.0)
            throw new ArgumentOutOfRangeException(nameof(SpawnTimeSec));
        if (DespawnTimeSec is { } d && (!double.IsFinite(d) || d < SpawnTimeSec))
            throw new ArgumentOutOfRangeException(nameof(DespawnTimeSec));
    }

    public bool IsActiveAt(double simTimeSec) =>
        simTimeSec >= SpawnTimeSec - 1e-9 && (!DespawnTimeSec.HasValue || simTimeSec <= DespawnTimeSec.Value + 1e-9);

    public (Vec3 PositionWorldM, Vec3 VelocityWorldMps) EvaluateAt(double simTimeSec, OceanEnvironmentField? ocean = null)
    {
        double elapsed = Math.Max(0.0, simTimeSec - SpawnTimeSec);
        Vec3 driftVel = DriftsWithWaterCurrent && ocean is not null
            ? ocean.GetWaterVelocityWorldMps(InitialPositionWorldM, simTimeSec)
            : Vec3.Zero;
        Vec3 totalVel = ConstantVelocityWorldMps + new Vec3(driftVel.X, driftVel.Y, 0.0);
        Vec3 pos = InitialPositionWorldM + (totalVel * elapsed);
        if (ocean is not null && DriftsWithWaterCurrent)
        {
            double surfZ = ocean.GetSurfaceElevationZ(pos.X, pos.Y, simTimeSec);
            pos = new Vec3(pos.X, pos.Y, surfZ);
        }
        return (pos, totalVel);
    }
}

/// <summary>
/// Deterministic spectral irregular-wave generator (Pierson-Moskowitz / directional Airy superposition)
/// guaranteeing exact significant wave height energy conservation <c>H_s = 4 * sqrt(sum(0.5 * A_i^2))</c>.
/// </summary>
public static class WaveSpectrumFactory
{
    /// <summary>
    /// Creates a regular monochromatic Airy wave component from wave height <paramref name="waveHeightM"/> (crest-to-trough),
    /// wave period <paramref name="periodSec"/>, and propagation direction <paramref name="directionRad"/>.
    /// Uses deep-water dispersion <c>lambda = g * T^2 / (2 * pi)</c>.
    /// </summary>
    public static WaveComponent CreateRegularWave(
        double waveHeightM,
        double periodSec,
        double directionRad = 0.0,
        double phaseRad = 0.0,
        double gravityMps2 = GravityDynamicsModel.StandardGravityMps2)
    {
        if (!double.IsFinite(waveHeightM) || waveHeightM < 0.0)
            throw new ArgumentOutOfRangeException(nameof(waveHeightM));
        if (!double.IsFinite(periodSec) || periodSec <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(periodSec));
        if (!double.IsFinite(gravityMps2) || gravityMps2 <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(gravityMps2));

        double wavelengthM = (gravityMps2 * periodSec * periodSec) / (2.0 * Math.PI);
        return new WaveComponent(
            AmplitudeM: 0.5 * waveHeightM,
            WavelengthM: wavelengthM,
            DirectionRad: directionRad,
            PhaseRad: phaseRad);
    }

    /// <summary>
    /// Creates a deterministic multi-component irregular sea state from a Pierson-Moskowitz energy density spectrum
    /// <c>S(omega) = (5/16) * H_s^2 * omega_p^4 * omega^-5 * exp(-(5/4) * (omega_p / omega)^4)</c>,
    /// normalized so discrete spectral energy matches <c>m_0 = (H_s / 4)^2</c> to floating-point precision.
    /// Phases and directional spreading are derived deterministically via splitmix64 from <paramref name="seed"/>.
    /// </summary>
    public static WaveComponent[] CreateIrregularPiersonMoskowitz(
        double significantWaveHeightM,
        double peakPeriodSec,
        double meanDirectionRad,
        int componentCount = 12,
        double directionalSpreadRad = 0.35,
        ulong seed = 1337,
        double gravityMps2 = GravityDynamicsModel.StandardGravityMps2)
    {
        if (!double.IsFinite(significantWaveHeightM) || significantWaveHeightM < 0.0)
            throw new ArgumentOutOfRangeException(nameof(significantWaveHeightM));
        if (!double.IsFinite(peakPeriodSec) || peakPeriodSec <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(peakPeriodSec));
        if (componentCount < 1 || componentCount > 128)
            throw new ArgumentOutOfRangeException(nameof(componentCount));
        if (!double.IsFinite(directionalSpreadRad) || directionalSpreadRad < 0.0)
            throw new ArgumentOutOfRangeException(nameof(directionalSpreadRad));

        if (significantWaveHeightM <= 1e-12)
            return Array.Empty<WaveComponent>();

        double omegaP = (2.0 * Math.PI) / peakPeriodSec;
        double omegaMin = 0.55 * omegaP;
        double omegaMax = 2.60 * omegaP;
        double dOmega = (omegaMax - omegaMin) / componentCount;

        var omegas = new double[componentCount];
        var rawWeights = new double[componentCount];
        double sumWeights = 0.0;

        for (int i = 0; i < componentCount; i++)
        {
            double omega = omegaMin + (i + 0.5) * dOmega;
            omegas[i] = omega;
            double r = omegaP / omega;
            double r4 = r * r * r * r;
            double s = Math.Pow(omega, -5.0) * Math.Exp(-1.25 * r4);
            rawWeights[i] = s * dOmega;
            sumWeights += rawWeights[i];
        }

        // Normalize amplitudes so discrete variance m0 = sum(0.5 * A_i^2) == (Hs / 4)^2 identically!
        double targetM0 = (significantWaveHeightM * significantWaveHeightM) / 16.0;
        var result = new WaveComponent[componentCount];
        ulong state = seed == 0 ? 0x9E3779B97F4A7C15UL : seed;

        for (int i = 0; i < componentCount; i++)
        {
            double m0i = targetM0 * (rawWeights[i] / sumWeights);
            double amp = Math.Sqrt(2.0 * m0i);
            double wavelength = (2.0 * Math.PI * gravityMps2) / (omegas[i] * omegas[i]);

            double uPhase = NextUnit(ref state);
            double uDir = NextUnit(ref state);
            double phase = uPhase * 2.0 * Math.PI;
            double dirOffset = directionalSpreadRad > 0.0 ? (uDir * 2.0 - 1.0) * directionalSpreadRad : 0.0;

            result[i] = new WaveComponent(amp, wavelength, meanDirectionRad + dirOffset, phase);
        }

        return result;
    }

    /// <summary>
    /// Computes the discrete significant wave height <c>H_s = 4 * sqrt(sum(0.5 * A_i^2))</c> of a wave spectrum.
    /// </summary>
    public static double ComputeSignificantWaveHeightM(IReadOnlyList<WaveComponent> components)
    {
        ArgumentNullException.ThrowIfNull(components);
        double m0 = 0.0;
        for (int i = 0; i < components.Count; i++)
            m0 += 0.5 * components[i].AmplitudeM * components[i].AmplitudeM;
        return 4.0 * Math.Sqrt(m0);
    }

    private static double NextUnit(ref ulong x)
    {
        x += 0x9E3779B97F4A7C15UL;
        ulong z = x;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        z ^= z >> 31;
        return (z >> 11) * (1.0 / (1UL << 53));
    }
}
