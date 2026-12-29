using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Simulation.Environment;
using Hydronom.Simulation.Dynamics;

namespace Hydronom.Simulation.Environment;

/// <summary>
/// Single linear Airy sinusoidal wave component for deterministic spectral sea-state superposition.
/// </summary>
public readonly record struct WaveComponent(
    double AmplitudeM,
    double WavelengthM,
    double DirectionRad = 0.0,
    double PhaseRad = 0.0)
{
    public void Validate()
    {
        if (!double.IsFinite(AmplitudeM) || AmplitudeM < 0.0)
            throw new ArgumentOutOfRangeException(nameof(AmplitudeM), AmplitudeM, "Wave amplitude must be finite and non-negative [m].");

        if (!double.IsFinite(WavelengthM) || WavelengthM <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(WavelengthM), WavelengthM, "Wavelength must be finite and strictly positive [m].");

        if (!double.IsFinite(DirectionRad))
            throw new ArgumentOutOfRangeException(nameof(DirectionRad), DirectionRad, "Wave direction must be finite [rad].");

        if (!double.IsFinite(PhaseRad))
            throw new ArgumentOutOfRangeException(nameof(PhaseRad), PhaseRad, "Wave phase must be finite [rad].");
    }

    public double WaveNumber => (2.0 * Math.PI) / WavelengthM;

    public double AngularFrequency(double gravityMps2 = GravityDynamicsModel.StandardGravityMps2)
        => Math.Sqrt(gravityMps2 * WaveNumber);
}

/// <summary>
/// Deterministic 3D marine and ocean environment field providing:
/// - Free-surface elevation η(x, y, t) via spectral/sinusoidal Airy wave superposition
/// - 3D water current velocity field with depth-shear profile
/// - Airy wave orbital water velocity with exponential depth attenuation
/// - Surface wind vector field above the water surface
///
/// Pure function of (worldPosition, simulationTimeSec) so multi-stage RK4 integration
/// remains strictly deterministic and order-accurate.
/// </summary>
public sealed class OceanEnvironmentField
{
    public const double DefaultSeawaterDensityKgM3 = 1025.0;
    public const double DefaultFreshwaterDensityKgM3 = 997.0;
    public const double DefaultAirDensityKgM3 = 1.225;

    private readonly WaveComponent[] _waves;
    private readonly MovingEnvironmentObject[] _movingObjects;

    public OceanEnvironmentField(
        double waterSurfaceZ = 0.0,
        double fluidDensityKgM3 = DefaultSeawaterDensityKgM3,
        double airDensityKgM3 = DefaultAirDensityKgM3,
        Vec3 uniformCurrentWorldMps = default,
        double currentDepthDecayPerMeter = 0.0,
        Vec3 surfaceWindWorldMps = default,
        IEnumerable<WaveComponent>? waveComponents = null,
        double gravityMps2 = GravityDynamicsModel.StandardGravityMps2,
        IWaterCurrentField? currentField = null,
        double? waterDepthM = null,
        double surfaceTemperatureC = 18.0,
        double deepTemperatureC = 6.0,
        double thermoclineDepthM = 20.0,
        double pycnoclineDensityDeltaKgM3 = 0.0,
        double surfaceOpticalVisibilityM = 12.0,
        IEnumerable<MovingEnvironmentObject>? movingObjects = null)
    {
        if (!double.IsFinite(waterSurfaceZ))
            throw new ArgumentOutOfRangeException(nameof(waterSurfaceZ), waterSurfaceZ, "Water surface Z level must be finite [m].");

        if (!double.IsFinite(fluidDensityKgM3) || fluidDensityKgM3 <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(fluidDensityKgM3), fluidDensityKgM3, "Fluid density must be finite and strictly positive [kg/m^3].");

        if (!double.IsFinite(airDensityKgM3) || airDensityKgM3 <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(airDensityKgM3), airDensityKgM3, "Air density must be finite and strictly positive [kg/m^3].");

        if (!IsFiniteVec(uniformCurrentWorldMps))
            throw new ArgumentException("Uniform current velocity must be finite [m/s].", nameof(uniformCurrentWorldMps));

        if (!double.IsFinite(currentDepthDecayPerMeter) || currentDepthDecayPerMeter < 0.0)
            throw new ArgumentOutOfRangeException(nameof(currentDepthDecayPerMeter), currentDepthDecayPerMeter, "Current depth decay rate must be finite and non-negative [1/m].");

        if (!IsFiniteVec(surfaceWindWorldMps))
            throw new ArgumentException("Surface wind velocity must be finite [m/s].", nameof(surfaceWindWorldMps));

        if (!double.IsFinite(gravityMps2) || gravityMps2 <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(gravityMps2), gravityMps2, "Gravity must be finite and strictly positive [m/s^2].");

        if (waterDepthM is { } wd && (!double.IsFinite(wd) || wd <= 0.0))
            throw new ArgumentOutOfRangeException(nameof(waterDepthM), "Water depth must be finite and strictly positive [m].");

        if (!double.IsFinite(surfaceTemperatureC) || !double.IsFinite(deepTemperatureC))
            throw new ArgumentOutOfRangeException(nameof(surfaceTemperatureC), "Water temperatures must be finite [C].");

        if (!double.IsFinite(thermoclineDepthM) || thermoclineDepthM <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(thermoclineDepthM), "Thermocline depth scale must be finite and positive [m].");

        if (!double.IsFinite(pycnoclineDensityDeltaKgM3) || pycnoclineDensityDeltaKgM3 < 0.0)
            throw new ArgumentOutOfRangeException(nameof(pycnoclineDensityDeltaKgM3), "Pycnocline density increase must be finite and non-negative [kg/m^3].");

        if (!double.IsFinite(surfaceOpticalVisibilityM) || surfaceOpticalVisibilityM <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(surfaceOpticalVisibilityM), "Surface optical visibility must be finite and positive [m].");

        var waves = waveComponents?.ToArray() ?? Array.Empty<WaveComponent>();
        foreach (var wave in waves)
            wave.Validate();

        var objs = movingObjects?.ToArray() ?? Array.Empty<MovingEnvironmentObject>();
        foreach (var obj in objs)
            obj.Validate();

        WaterSurfaceZ = waterSurfaceZ;
        FluidDensityKgM3 = fluidDensityKgM3;
        AirDensityKgM3 = airDensityKgM3;
        UniformCurrentWorldMps = uniformCurrentWorldMps;
        CurrentDepthDecayPerMeter = currentDepthDecayPerMeter;
        SurfaceWindWorldMps = surfaceWindWorldMps;
        GravityMps2 = gravityMps2;
        CurrentField = currentField;
        WaterDepthM = waterDepthM;
        SurfaceTemperatureC = surfaceTemperatureC;
        DeepTemperatureC = deepTemperatureC;
        ThermoclineDepthM = thermoclineDepthM;
        PycnoclineDensityDeltaKgM3 = pycnoclineDensityDeltaKgM3;
        SurfaceOpticalVisibilityM = surfaceOpticalVisibilityM;
        _waves = waves;
        _movingObjects = objs;
    }

    public static OceanEnvironmentField CalmSeawater { get; } = new(fluidDensityKgM3: DefaultSeawaterDensityKgM3);

    public static OceanEnvironmentField CalmFreshwater { get; } = new(fluidDensityKgM3: DefaultFreshwaterDensityKgM3);

    public double WaterSurfaceZ { get; }
    public double FluidDensityKgM3 { get; }
    public double AirDensityKgM3 { get; }
    public Vec3 UniformCurrentWorldMps { get; }
    public double CurrentDepthDecayPerMeter { get; }
    public Vec3 SurfaceWindWorldMps { get; }
    public double GravityMps2 { get; }
    public IWaterCurrentField? CurrentField { get; }
    public double? WaterDepthM { get; }
    public double SurfaceTemperatureC { get; }
    public double DeepTemperatureC { get; }
    public double ThermoclineDepthM { get; }
    public double PycnoclineDensityDeltaKgM3 { get; }
    public double SurfaceOpticalVisibilityM { get; }
    public IReadOnlyList<WaveComponent> WaveComponents => _waves;
    public IReadOnlyList<MovingEnvironmentObject> MovingObjects => _movingObjects;

    public static OceanEnvironmentField FromSimEnvironmentState(SimEnvironmentState state)
    {
        var safe = state.Sanitized();
        var current = safe.Current.Enabled
            ? new Vec3(safe.Current.VelocityWorld.X, safe.Current.VelocityWorld.Y, safe.Current.VelocityWorld.Z)
            : (safe.Water.Enabled
                ? new Vec3(safe.Water.CurrentVelocityWorld.X, safe.Water.CurrentVelocityWorld.Y, safe.Water.CurrentVelocityWorld.Z)
                : Vec3.Zero);

        var wind = safe.Wind.Enabled
            ? new Vec3(safe.Wind.VelocityWorld.X, safe.Wind.VelocityWorld.Y, safe.Wind.VelocityWorld.Z)
            : Vec3.Zero;

        var waves = safe.Water.Enabled && safe.Water.WaveHeightMeters > 1e-6
            ? new[]
            {
                new WaveComponent(
                    AmplitudeM: 0.5 * safe.Water.WaveHeightMeters,
                    WavelengthM: Math.Max(4.0, 12.0 * safe.Water.WaveHeightMeters),
                    DirectionRad: safe.Water.WaveDirectionDeg * (Math.PI / 180.0),
                    PhaseRad: 0.0)
            }
            : Array.Empty<WaveComponent>();

        double gravity = Math.Abs(safe.GravityWorld.Z) > 1e-6
            ? Math.Abs(safe.GravityWorld.Z)
            : GravityDynamicsModel.StandardGravityMps2;

        return new OceanEnvironmentField(
            waterSurfaceZ: safe.Water.WaterLevelZ,
            fluidDensityKgM3: safe.Water.DensityKgM3,
            uniformCurrentWorldMps: current,
            surfaceWindWorldMps: wind,
            waveComponents: waves,
            gravityMps2: gravity);
    }

    private double ResolveWaveAngularFrequency(in WaveComponent w)
    {
        double k = w.WaveNumber;
        if (WaterDepthM is { } h)
        {
            double kh = k * h;
            return Math.Sqrt(GravityMps2 * k * Math.Tanh(Math.Min(kh, 40.0)));
        }
        return w.AngularFrequency(GravityMps2);
    }

    /// <summary>
    /// Computes free-surface elevation Z_surface(x, y, t) = WaterSurfaceZ + Σ A_i cos(k_i·(x cos θ + y sin θ) - ω_i t + φ_i).
    /// </summary>
    public double GetSurfaceElevationZ(double x, double y, double simulationTimeSec)
    {
        double eta = WaterSurfaceZ;
        for (int i = 0; i < _waves.Length; i++)
        {
            ref readonly var w = ref _waves[i];
            if (w.AmplitudeM <= 0.0)
                continue;

            double k = w.WaveNumber;
            double omega = ResolveWaveAngularFrequency(in w);
            double proj = (x * Math.Cos(w.DirectionRad)) + (y * Math.Sin(w.DirectionRad));
            double phase = (k * proj) - (omega * simulationTimeSec) + w.PhaseRad;
            eta += w.AmplitudeM * Math.Cos(phase);
        }

        return eta;
    }

    /// <summary>
    /// Computes the vertical submersion fraction in [0, 1] for a body centered at <paramref name="worldPositionM"/>
    /// with characteristic vertical hull height <paramref name="hullHeightM"/>.
    /// </summary>
    public double GetSubmersionFraction(Vec3 worldPositionM, double hullHeightM, double simulationTimeSec)
    {
        if (!double.IsFinite(hullHeightM) || hullHeightM <= 1e-6)
        {
            double surf = GetSurfaceElevationZ(worldPositionM.X, worldPositionM.Y, simulationTimeSec);
            return worldPositionM.Z <= surf ? 1.0 : 0.0;
        }

        double surfaceZ = GetSurfaceElevationZ(worldPositionM.X, worldPositionM.Y, simulationTimeSec);
        double halfH = 0.5 * hullHeightM;
        double topZ = worldPositionM.Z + halfH;
        double bottomZ = worldPositionM.Z - halfH;

        if (surfaceZ >= topZ)
            return 1.0;

        if (surfaceZ <= bottomZ)
            return 0.0;

        return (surfaceZ - bottomZ) / hullHeightM;
    }

    /// <summary>
    /// Samples depth-dependent density, temperature, viscosity, hydrostatic pressure, optical visibility,
    /// wave depth regime, and explicit physical validity bounds at <paramref name="worldPositionM"/>.
    /// </summary>
    public MarineColumnSample SampleMarineColumn(Vec3 worldPositionM, double simulationTimeSec)
    {
        double surfaceZ = GetSurfaceElevationZ(worldPositionM.X, worldPositionM.Y, simulationTimeSec);
        double depth = Math.Max(0.0, surfaceZ - worldPositionM.Z);
        double frac = 1.0 - Math.Exp(-depth / ThermoclineDepthM);
        double tempC = SurfaceTemperatureC + (DeepTemperatureC - SurfaceTemperatureC) * frac;
        double density = FluidDensityKgM3 + PycnoclineDensityDeltaKgM3 * frac;

        // Standard water dynamic viscosity correlation mu(T) [Pa*s] (~1.08e-3 Pa*s at 18C, ~1.52e-3 Pa*s at 6C)
        double tempK = Math.Clamp(tempC, 0.0, 40.0) + 273.15;
        double muPaS = 2.414e-5 * Math.Pow(10.0, 247.8 / (tempK - 140.0));
        double nuM2S = muPaS / density;
        double pressureKPa = MarineHydrodynamicsModel.StandardAtmosphericPressureKPa + (density * GravityMps2 * depth * 1e-3);
        double visibilityM = SurfaceOpticalVisibilityM * Math.Exp(-0.04 * depth);

        WaveDepthRegime regime = WaveDepthRegime.DeepWater;
        MarineModelValidityFlags flags = MarineModelValidityFlags.Valid;
        if (_waves.Length > 0)
        {
            flags |= MarineModelValidityFlags.UnvalidatedRepresentativeSpectrum;
            double maxH = 0.0;
            for (int i = 0; i < _waves.Length; i++)
            {
                double hWave = 2.0 * _waves[i].AmplitudeM;
                maxH = Math.Max(maxH, hWave);
                if (hWave / _waves[i].WavelengthM > (1.0 / 7.0))
                    flags |= MarineModelValidityFlags.OutOfScopeWaveSteepnessBreaking;

                if (WaterDepthM is { } h)
                {
                    double kh = _waves[i].WaveNumber * h;
                    if (kh <= 0.31)
                        regime = WaveDepthRegime.ShallowWater;
                    else if (kh <= Math.PI && regime == WaveDepthRegime.DeepWater)
                        regime = WaveDepthRegime.IntermediateDepth;
                }
            }

            if (WaterDepthM is { } totalH)
            {
                if (maxH / totalH > 0.78)
                    flags |= MarineModelValidityFlags.OutOfScopeShallowSurfBreaking;
                if (depth > totalH + 1e-6)
                    flags |= MarineModelValidityFlags.OutOfScopeNegativeDepthAboveSeabed;
            }
        }
        else if (WaterDepthM is { } totalHCalm && depth > totalHCalm + 1e-6)
        {
            flags |= MarineModelValidityFlags.OutOfScopeNegativeDepthAboveSeabed;
        }

        return new MarineColumnSample(
            DepthBelowSurfaceM: depth,
            WaterDepthTotalM: WaterDepthM,
            DensityKgM3: density,
            TemperatureC: tempC,
            DynamicViscosityPaS: muPaS,
            KinematicViscosityM2PerS: nuM2S,
            HydrostaticPressureKPa: pressureKPa,
            OpticalVisibilityM: visibilityM,
            DepthRegime: regime,
            ValidityFlags: flags);
    }

    /// <summary>
    /// Computes the total 3D water velocity (mean/dynamic current + Airy wave orbital velocity) at <paramref name="worldPositionM"/>.
    /// </summary>
    public Vec3 GetWaterVelocityWorldMps(Vec3 worldPositionM, double simulationTimeSec)
    {
        double surfaceZ = GetSurfaceElevationZ(worldPositionM.X, worldPositionM.Y, simulationTimeSec);
        double depthBelowSurface = Math.Max(0.0, surfaceZ - worldPositionM.Z);

        double depthScale = CurrentDepthDecayPerMeter > 0.0
            ? Math.Exp(-CurrentDepthDecayPerMeter * depthBelowSurface)
            : 1.0;

        var total = (UniformCurrentWorldMps * depthScale) +
                    (CurrentField?.EvaluateWorldVelocityMps(worldPositionM, simulationTimeSec) ?? Vec3.Zero);

        for (int i = 0; i < _waves.Length; i++)
        {
            ref readonly var w = ref _waves[i];
            if (w.AmplitudeM <= 0.0)
                continue;

            double k = w.WaveNumber;
            double omega = ResolveWaveAngularFrequency(in w);
            double cosDir = Math.Cos(w.DirectionRad);
            double sinDir = Math.Sin(w.DirectionRad);
            double proj = (worldPositionM.X * cosDir) + (worldPositionM.Y * sinDir);
            double phase = (k * proj) - (omega * simulationTimeSec) + w.PhaseRad;

            double horizAmp;
            double vertAmp;
            if (WaterDepthM is { } h && (k * h) < 20.0)
            {
                double clampedDepth = Math.Min(depthBelowSurface, h);
                double sinhKh = Math.Max(1e-6, Math.Sinh(k * h));
                horizAmp = w.AmplitudeM * omega * (Math.Cosh(k * (h - clampedDepth)) / sinhKh);
                vertAmp = w.AmplitudeM * omega * (Math.Sinh(k * (h - clampedDepth)) / sinhKh);
            }
            else
            {
                double attenuation = Math.Exp(-k * depthBelowSurface);
                horizAmp = w.AmplitudeM * omega * attenuation;
                vertAmp = horizAmp;
            }

            double horiz = horizAmp * Math.Cos(phase);
            double vert = vertAmp * Math.Sin(phase);
            total += new Vec3(horiz * cosDir, horiz * sinDir, vert);
        }

        return total;
    }

    /// <summary>
    /// Computes analytical local Airy wave fluid parcel acceleration <c>du_w / dt</c> [m/s^2]
    /// for Froude-Krylov / Morison inertial wave force computation. Strictly zero when calm.
    /// </summary>
    public Vec3 GetWaterAccelerationWorldMps2(Vec3 worldPositionM, double simulationTimeSec)
    {
        if (_waves.Length == 0)
            return Vec3.Zero;

        double surfaceZ = GetSurfaceElevationZ(worldPositionM.X, worldPositionM.Y, simulationTimeSec);
        double depthBelowSurface = Math.Max(0.0, surfaceZ - worldPositionM.Z);
        var accel = Vec3.Zero;

        for (int i = 0; i < _waves.Length; i++)
        {
            ref readonly var w = ref _waves[i];
            if (w.AmplitudeM <= 0.0)
                continue;

            double k = w.WaveNumber;
            double omega = ResolveWaveAngularFrequency(in w);
            double cosDir = Math.Cos(w.DirectionRad);
            double sinDir = Math.Sin(w.DirectionRad);
            double proj = (worldPositionM.X * cosDir) + (worldPositionM.Y * sinDir);
            double phase = (k * proj) - (omega * simulationTimeSec) + w.PhaseRad;

            double horizAmp;
            double vertAmp;
            if (WaterDepthM is { } h && (k * h) < 20.0)
            {
                double clampedDepth = Math.Min(depthBelowSurface, h);
                double sinhKh = Math.Max(1e-6, Math.Sinh(k * h));
                horizAmp = w.AmplitudeM * omega * omega * (Math.Cosh(k * (h - clampedDepth)) / sinhKh);
                vertAmp = w.AmplitudeM * omega * omega * (Math.Sinh(k * (h - clampedDepth)) / sinhKh);
            }
            else
            {
                double attenuation = Math.Exp(-k * depthBelowSurface);
                horizAmp = w.AmplitudeM * omega * omega * attenuation;
                vertAmp = horizAmp;
            }

            // d/dt [cos(kx - wt)] = +w*sin(phase), d/dt [sin(kx - wt)] = -w*cos(phase)
            double aHoriz = horizAmp * Math.Sin(phase);
            double aVert = -vertAmp * Math.Cos(phase);
            accel += new Vec3(aHoriz * cosDir, aHoriz * sinDir, aVert);
        }

        return accel;
    }

    public IReadOnlyList<(MovingEnvironmentObject Spec, Vec3 PositionWorldM, Vec3 VelocityWorldMps)> EvaluateActiveMovingObjects(double simulationTimeSec)
    {
        if (_movingObjects.Length == 0)
            return Array.Empty<(MovingEnvironmentObject, Vec3, Vec3)>();

        var list = new List<(MovingEnvironmentObject, Vec3, Vec3)>();
        for (int i = 0; i < _movingObjects.Length; i++)
        {
            if (_movingObjects[i].IsActiveAt(simulationTimeSec))
            {
                var (pos, vel) = _movingObjects[i].EvaluateAt(simulationTimeSec, this);
                list.Add((_movingObjects[i], pos, vel));
            }
        }
        return list;
    }

    /// <summary>
    /// Computes wind velocity in world frame at <paramref name="worldPositionM"/> (zero below water surface).
    /// </summary>
    public Vec3 GetWindVelocityWorldMps(Vec3 worldPositionM, double simulationTimeSec)
    {
        double surfaceZ = GetSurfaceElevationZ(worldPositionM.X, worldPositionM.Y, simulationTimeSec);
        return worldPositionM.Z >= surfaceZ - 1e-6 ? SurfaceWindWorldMps : Vec3.Zero;
    }

    private static bool IsFiniteVec(Vec3 v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);
}
