using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Simulation.Dynamics;

namespace Hydronom.Simulation.Environment;

/// <summary>
/// Explicit physical validity scope flags for atmospheric model evaluations.
/// </summary>
[Flags]
public enum AtmosphereValidityFlags
{
    Valid = 0,
    OutOfScopeAboveTroposphere11Km = 1 << 0,
    OutOfScopeNegativeAltitude = 1 << 1,
    UnvalidatedRepresentativeTurbulence = 1 << 2
}

/// <summary>
/// Deterministic 1-cosine discrete wind gust event (MIL-F-8785C / EASA CS-25 standard profile):
/// <c>g(t) = 0.5 * PeakDeltaWind * (1 - cos(2 * pi * (t - StartTime) / Duration))</c> for <c>t in [Start, Start + Duration]</c>.
/// C1-continuous with zero value and zero slope at endpoints so RK4 accuracy is preserved.
/// </summary>
public sealed record WindGustEvent(
    string GustId,
    double StartTimeSec,
    double DurationSec,
    Vec3 PeakDeltaWindWorldMps)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(GustId))
            throw new ArgumentException("GustId is required.", nameof(GustId));
        if (!double.IsFinite(StartTimeSec) || StartTimeSec < 0.0)
            throw new ArgumentOutOfRangeException(nameof(StartTimeSec));
        if (!double.IsFinite(DurationSec) || DurationSec <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(DurationSec));
        if (!double.IsFinite(PeakDeltaWindWorldMps.X) || !double.IsFinite(PeakDeltaWindWorldMps.Y) || !double.IsFinite(PeakDeltaWindWorldMps.Z))
            throw new ArgumentException("PeakDeltaWindWorldMps must be finite.", nameof(PeakDeltaWindWorldMps));
    }

    public Vec3 EvaluateDeltaWindWorldMps(double simulationTimeSec)
    {
        double tau = simulationTimeSec - StartTimeSec;
        if (tau <= 0.0 || tau >= DurationSec)
            return Vec3.Zero;

        double factor = 0.5 * (1.0 - Math.Cos((2.0 * Math.PI * tau) / DurationSec));
        return PeakDeltaWindWorldMps * factor;
    }
}

/// <summary>
/// Complete local atmospheric state sampled at <c>(worldPositionM, simulationTimeSec)</c>.
/// </summary>
public readonly record struct AtmosphereSample(
    double AltitudeM,
    double TemperatureK,
    double PressurePa,
    double AirDensityKgM3,
    double DynamicViscosityPaS,
    Vec3 MeanWindWorldMps,
    Vec3 GustWindWorldMps,
    Vec3 TurbulenceWindWorldMps,
    Vec3 TotalWindWorldMps,
    double MeteorologicalVisibilityM,
    double ExtinctionCoeffPerM,
    AtmosphereValidityFlags ValidityFlags);

/// <summary>
/// Environmental observation degradation parameters directly consumable by LiDAR, camera,
/// GNSS, and underwater optical/acoustic sensor models without breaking sensor interfaces.
/// </summary>
public readonly record struct SensorObservationConditions(
    double AtmosphericVisibilityM,
    double ExtinctionCoeffPerM,
    double EffectiveLidarMaxRangeM,
    double OpticalContrastFactor,
    double GnssNoiseMultiplier,
    double? UnderwaterOpticalVisibilityM,
    double? AcousticTurbidityFactor);

/// <summary>
/// Deterministic spatially and temporally varying dynamic atmosphere engine (P06-P2):
/// - Exact ISA Troposphere altitude-dependent temperature, pressure, air density, and Sutherland viscosity (0..11 km)
/// - Spatially varying wind (vertical boundary-layer shear + horizontal spatial gradient + optional time ramp)
/// - C1-smooth deterministic 1-cosine discrete wind gusts
/// - Deterministic seeded band-limited harmonic turbulence (pure function of position &amp; time -> RK4-safe!)
/// - Koschmieder / Beer-Lambert visibility and sensor observation degradation conditions
/// </summary>
public sealed class DynamicAtmosphereField
{
    public const double SeaLevelTempK = 288.15;
    public const double SeaLevelPressurePa = 101_325.0;
    public const double TroposphereLapseRateKPerM = 0.0065;
    public const double GasConstantAirJPerKgK = 287.05287;
    public const double TroposphereCeilingM = 11_000.0;
    public const double KoschmiederConstant = 3.912023005428146; // -ln(0.02)

    private readonly WindGustEvent[] _gusts;
    private readonly double[] _turbFreqRadPerSec;
    private readonly double[] _turbWaveNumPerM;
    private readonly double[] _turbPhaseX;
    private readonly double[] _turbPhaseY;
    private readonly double[] _turbPhaseZ;

    public DynamicAtmosphereField(
        Vec3 baseWindWorldMps = default,
        Vec3 windTimeRateMpsPerSec = default,
        double maxWindRampDurationSec = 0.0,
        double verticalWindShearPerMeter = 0.0,
        double horizontalWindGradientDuDyPerSec = 0.0,
        double turbulenceIntensityMps = 0.0,
        double turbulenceCorrelationLengthM = 25.0,
        ulong turbulenceSeed = 2026,
        double meteorologicalVisibilityM = 10_000.0,
        double precipitationRateMmPerHr = 0.0,
        IEnumerable<WindGustEvent>? gusts = null,
        double gravityMps2 = GravityDynamicsModel.StandardGravityMps2)
    {
        if (!IsFiniteVec(baseWindWorldMps) || !IsFiniteVec(windTimeRateMpsPerSec))
            throw new ArgumentException("Wind vectors must be finite.");
        if (!double.IsFinite(maxWindRampDurationSec) || maxWindRampDurationSec < 0.0)
            throw new ArgumentOutOfRangeException(nameof(maxWindRampDurationSec));
        if (!double.IsFinite(verticalWindShearPerMeter))
            throw new ArgumentOutOfRangeException(nameof(verticalWindShearPerMeter));
        if (!double.IsFinite(horizontalWindGradientDuDyPerSec))
            throw new ArgumentOutOfRangeException(nameof(horizontalWindGradientDuDyPerSec));
        if (!double.IsFinite(turbulenceIntensityMps) || turbulenceIntensityMps < 0.0)
            throw new ArgumentOutOfRangeException(nameof(turbulenceIntensityMps));
        if (!double.IsFinite(turbulenceCorrelationLengthM) || turbulenceCorrelationLengthM <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(turbulenceCorrelationLengthM));
        if (!double.IsFinite(meteorologicalVisibilityM) || meteorologicalVisibilityM <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(meteorologicalVisibilityM));
        if (!double.IsFinite(precipitationRateMmPerHr) || precipitationRateMmPerHr < 0.0)
            throw new ArgumentOutOfRangeException(nameof(precipitationRateMmPerHr));
        if (!double.IsFinite(gravityMps2) || gravityMps2 <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(gravityMps2));

        var gArr = gusts?.ToArray() ?? Array.Empty<WindGustEvent>();
        foreach (var g in gArr)
            g.Validate();

        BaseWindWorldMps = baseWindWorldMps;
        WindTimeRateMpsPerSec = windTimeRateMpsPerSec;
        MaxWindRampDurationSec = maxWindRampDurationSec;
        VerticalWindShearPerMeter = verticalWindShearPerMeter;
        HorizontalWindGradientDuDyPerSec = horizontalWindGradientDuDyPerSec;
        TurbulenceIntensityMps = turbulenceIntensityMps;
        TurbulenceCorrelationLengthM = turbulenceCorrelationLengthM;
        TurbulenceSeed = turbulenceSeed;
        MeteorologicalVisibilityM = meteorologicalVisibilityM;
        PrecipitationRateMmPerHr = precipitationRateMmPerHr;
        GravityMps2 = gravityMps2;
        _gusts = gArr;

        // Precompute 8 deterministic band-limited harmonic modes (Dryden-like continuous spatiotemporal field)
        const int modes = 8;
        _turbFreqRadPerSec = new double[modes];
        _turbWaveNumPerM = new double[modes];
        _turbPhaseX = new double[modes];
        _turbPhaseY = new double[modes];
        _turbPhaseZ = new double[modes];
        ulong st = turbulenceSeed == 0 ? 0x9E3779B97F4A7C15UL : turbulenceSeed;
        for (int i = 0; i < modes; i++)
        {
            double ratio = (i + 1.0) / modes;
            _turbWaveNumPerM[i] = (2.0 * Math.PI * (0.5 + 2.5 * ratio)) / turbulenceCorrelationLengthM;
            _turbFreqRadPerSec[i] = 0.35 + 1.85 * ratio;
            _turbPhaseX[i] = NextUnit(ref st) * 2.0 * Math.PI;
            _turbPhaseY[i] = NextUnit(ref st) * 2.0 * Math.PI;
            _turbPhaseZ[i] = NextUnit(ref st) * 2.0 * Math.PI;
        }
    }

    public static DynamicAtmosphereField CalmStandard { get; } = new();

    public Vec3 BaseWindWorldMps { get; }
    public Vec3 WindTimeRateMpsPerSec { get; }
    public double MaxWindRampDurationSec { get; }
    public double VerticalWindShearPerMeter { get; }
    public double HorizontalWindGradientDuDyPerSec { get; }
    public double TurbulenceIntensityMps { get; }
    public double TurbulenceCorrelationLengthM { get; }
    public ulong TurbulenceSeed { get; }
    public double MeteorologicalVisibilityM { get; }
    public double PrecipitationRateMmPerHr { get; }
    public double GravityMps2 { get; }
    public IReadOnlyList<WindGustEvent> Gusts => _gusts;

    /// <summary>
    /// Evaluates exact ISA troposphere density [kg/m^3], pressure [Pa], temperature [K], and viscosity [Pa*s]
    /// at geometric altitude <paramref name="altitudeM"/>.
    /// </summary>
    public (double TempK, double PressurePa, double DensityKgM3, double DynamicViscosityPaS, AtmosphereValidityFlags Flags)
        EvaluateIsaProperties(double altitudeM)
    {
        if (!double.IsFinite(altitudeM))
            throw new ArgumentOutOfRangeException(nameof(altitudeM));

        var flags = AtmosphereValidityFlags.Valid;
        if (altitudeM > TroposphereCeilingM)
            flags |= AtmosphereValidityFlags.OutOfScopeAboveTroposphere11Km;
        if (altitudeM < -500.0)
            flags |= AtmosphereValidityFlags.OutOfScopeNegativeAltitude;

        double hClamped = Math.Clamp(altitudeM, -500.0, TroposphereCeilingM);
        double tempK = SeaLevelTempK - TroposphereLapseRateKPerM * hClamped;
        double exponent = GravityMps2 / (GasConstantAirJPerKgK * TroposphereLapseRateKPerM);
        double pressurePa = SeaLevelPressurePa * Math.Pow(tempK / SeaLevelTempK, exponent);
        double densityKgM3 = pressurePa / (GasConstantAirJPerKgK * tempK);

        // Sutherland's formula for air dynamic viscosity [Pa*s]
        const double muRef = 1.716e-5;
        const double tRef = 273.15;
        const double suthS = 110.4;
        double muPaS = muRef * Math.Pow(tempK / tRef, 1.5) * ((tRef + suthS) / (tempK + suthS));

        return (tempK, pressurePa, densityKgM3, muPaS, flags);
    }

    public AtmosphereSample Sample(Vec3 worldPositionM, double simulationTimeSec)
    {
        if (!IsFiniteVec(worldPositionM) || !double.IsFinite(simulationTimeSec))
            throw new ArgumentOutOfRangeException(nameof(worldPositionM), "Evaluation coordinates and time must be finite.");

        double alt = worldPositionM.Z;
        var (tempK, pressurePa, density, muPaS, flags) = EvaluateIsaProperties(alt);

        double tClamped = MaxWindRampDurationSec > 0.0
            ? Math.Clamp(simulationTimeSec, 0.0, MaxWindRampDurationSec)
            : Math.Max(0.0, simulationTimeSec);

        var meanWind = BaseWindWorldMps + (WindTimeRateMpsPerSec * tClamped);

        if (Math.Abs(VerticalWindShearPerMeter) > 1e-12 && alt > 0.0)
        {
            double shearScale = 1.0 + VerticalWindShearPerMeter * alt;
            meanWind = new Vec3(meanWind.X * shearScale, meanWind.Y * shearScale, meanWind.Z);
        }

        if (Math.Abs(HorizontalWindGradientDuDyPerSec) > 1e-12)
        {
            meanWind += new Vec3(HorizontalWindGradientDuDyPerSec * worldPositionM.Y, 0.0, 0.0);
        }

        var gustWind = Vec3.Zero;
        for (int i = 0; i < _gusts.Length; i++)
            gustWind += _gusts[i].EvaluateDeltaWindWorldMps(simulationTimeSec);

        var turbWind = Vec3.Zero;
        if (TurbulenceIntensityMps > 1e-12)
        {
            flags |= AtmosphereValidityFlags.UnvalidatedRepresentativeTurbulence;
            double sx = 0.0, sy = 0.0, sz = 0.0;
            double invNorm = Math.Sqrt(2.0 / _turbFreqRadPerSec.Length);
            for (int i = 0; i < _turbFreqRadPerSec.Length; i++)
            {
                double k = _turbWaveNumPerM[i];
                double w = _turbFreqRadPerSec[i];
                sx += Math.Sin(k * worldPositionM.X + w * simulationTimeSec + _turbPhaseX[i]);
                sy += Math.Sin(k * worldPositionM.Y + w * simulationTimeSec + _turbPhaseY[i]);
                sz += Math.Sin(k * worldPositionM.Z + 0.7 * w * simulationTimeSec + _turbPhaseZ[i]);
            }
            // Vertical turbulence in neutral boundary layer is ~0.6x horizontal sigma
            turbWind = new Vec3(
                TurbulenceIntensityMps * invNorm * sx,
                TurbulenceIntensityMps * invNorm * sy,
                0.6 * TurbulenceIntensityMps * invNorm * sz);
        }

        // Precipitation degrades meteorological visibility smoothly via empirical Marshall-Palmer fog/rain attenuation
        double effectiveVisM = PrecipitationRateMmPerHr > 1e-6
            ? Math.Min(MeteorologicalVisibilityM, 1000.0 * (10.0 / (1.0 + 0.35 * Math.Pow(PrecipitationRateMmPerHr, 0.68))))
            : MeteorologicalVisibilityM;
        double extinctionPerM = KoschmiederConstant / Math.Max(1.0, effectiveVisM);

        return new AtmosphereSample(
            AltitudeM: alt,
            TemperatureK: tempK,
            PressurePa: pressurePa,
            AirDensityKgM3: density,
            DynamicViscosityPaS: muPaS,
            MeanWindWorldMps: meanWind,
            GustWindWorldMps: gustWind,
            TurbulenceWindWorldMps: turbWind,
            TotalWindWorldMps: meanWind + gustWind + turbWind,
            MeteorologicalVisibilityM: effectiveVisM,
            ExtinctionCoeffPerM: extinctionPerM,
            ValidityFlags: flags);
    }

    /// <summary>
    /// Computes physical sensor observation degradation parameters at <paramref name="worldPositionM"/>
    /// (suitable for LiDAR max-range derating, camera contrast attenuation, GNSS noise scaling, and underwater optics).
    /// </summary>
    public SensorObservationConditions EvaluateSensorObservationConditions(
        Vec3 worldPositionM,
        double simulationTimeSec,
        double nominalLidarRangeM = 30.0,
        OceanEnvironmentField? ocean = null)
    {
        var atmo = Sample(worldPositionM, simulationTimeSec);
        // Beer-Lambert LiDAR range attenuation: effective range bounded by atmospheric extinction & nominal range
        double visLimitedLidarM = Math.Min(nominalLidarRangeM, 0.65 * atmo.MeteorologicalVisibilityM);
        double opticalContrast = Math.Exp(-atmo.ExtinctionCoeffPerM * Math.Min(nominalLidarRangeM, 25.0));
        double gnssMult = 1.0 + 0.02 * PrecipitationRateMmPerHr;

        double? uwVis = null;
        double? acousticTurbidity = null;
        if (ocean is not null)
        {
            var col = ocean.SampleMarineColumn(worldPositionM, simulationTimeSec);
            uwVis = col.OpticalVisibilityM;
            acousticTurbidity = 1.0 + 0.015 * col.DepthBelowSurfaceM;
        }

        return new SensorObservationConditions(
            AtmosphericVisibilityM: atmo.MeteorologicalVisibilityM,
            ExtinctionCoeffPerM: atmo.ExtinctionCoeffPerM,
            EffectiveLidarMaxRangeM: Math.Max(0.5, visLimitedLidarM),
            OpticalContrastFactor: Math.Clamp(opticalContrast, 0.0, 1.0),
            GnssNoiseMultiplier: gnssMult,
            UnderwaterOpticalVisibilityM: uwVis,
            AcousticTurbidityFactor: acousticTurbidity);
    }

    private static bool IsFiniteVec(Vec3 v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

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
