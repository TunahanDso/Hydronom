using System;
using Hydronom.Core.Domain;

namespace Hydronom.Simulation.Environment;

/// <summary>
/// Local terrain surface properties evaluated at a world (X, Y) position in ENU coordinates (+Z up).
/// </summary>
public readonly record struct TerrainSurfaceSample(
    double HeightM,
    Vec3 NormalWorld,
    double SlopeRad,
    double FrictionCoefficient,
    double RollingResistanceCoefficient);

/// <summary>
/// Deterministic terrain height and surface property query interface (pure function of X, Y).
/// </summary>
public interface ITerrainHeightField
{
    string Name { get; }
    TerrainSurfaceSample Sample(double worldXM, double worldYM);
}

/// <summary>
/// Uniform horizontal terrain plane at a constant elevation Z.
/// </summary>
public sealed class FlatTerrainHeightField : ITerrainHeightField
{
    public FlatTerrainHeightField(
        double heightM = 0.0,
        double frictionCoefficient = 0.80,
        double rollingResistanceCoefficient = 0.02)
    {
        if (!double.IsFinite(heightM))
            throw new ArgumentOutOfRangeException(nameof(heightM), "Terrain height must be finite [m].");
        if (!double.IsFinite(frictionCoefficient) || frictionCoefficient < 0.0)
            throw new ArgumentOutOfRangeException(nameof(frictionCoefficient), "Friction coefficient must be finite and non-negative.");
        if (!double.IsFinite(rollingResistanceCoefficient) || rollingResistanceCoefficient < 0.0)
            throw new ArgumentOutOfRangeException(nameof(rollingResistanceCoefficient), "Rolling resistance must be finite and non-negative.");

        HeightM = heightM;
        FrictionCoefficient = frictionCoefficient;
        RollingResistanceCoefficient = rollingResistanceCoefficient;
    }

    public static FlatTerrainHeightField Asphalt { get; } = new(0.0, frictionCoefficient: 0.85, rollingResistanceCoefficient: 0.015);
    public static FlatTerrainHeightField WetAsphalt { get; } = new(0.0, frictionCoefficient: 0.55, rollingResistanceCoefficient: 0.018);
    public static FlatTerrainHeightField CompactedDirt { get; } = new(0.0, frictionCoefficient: 0.55, rollingResistanceCoefficient: 0.045);
    public static FlatTerrainHeightField Gravel { get; } = new(0.0, frictionCoefficient: 0.45, rollingResistanceCoefficient: 0.060);
    public static FlatTerrainHeightField Mud { get; } = new(0.0, frictionCoefficient: 0.30, rollingResistanceCoefficient: 0.110);
    public static FlatTerrainHeightField Ice { get; } = new(0.0, frictionCoefficient: 0.12, rollingResistanceCoefficient: 0.010);

    public string Name => "FlatTerrain";
    public double HeightM { get; }
    public double FrictionCoefficient { get; }
    public double RollingResistanceCoefficient { get; }

    public TerrainSurfaceSample Sample(double worldXM, double worldYM)
    {
        if (!double.IsFinite(worldXM) || !double.IsFinite(worldYM))
            throw new ArgumentOutOfRangeException(nameof(worldXM), "Terrain query coordinates must be finite.");

        return new TerrainSurfaceSample(
            HeightM: HeightM,
            NormalWorld: new Vec3(0.0, 0.0, 1.0),
            SlopeRad: 0.0,
            FrictionCoefficient: FrictionCoefficient,
            RollingResistanceCoefficient: RollingResistanceCoefficient);
    }
}

/// <summary>
/// Analytical inclined plane terrain: z(x, y) = baseHeightM + slopeX * x + slopeY * y.
/// Exact normal n = normalize(-slopeX, -slopeY, 1) and slope angle atan(sqrt(slopeX^2 + slopeY^2)).
/// </summary>
public sealed class SlopedPlaneTerrainHeightField : ITerrainHeightField
{
    private readonly Vec3 _normalWorld;
    private readonly double _slopeRad;

    public SlopedPlaneTerrainHeightField(
        double baseHeightM,
        double slopeX,
        double slopeY = 0.0,
        double frictionCoefficient = 0.75,
        double rollingResistanceCoefficient = 0.02)
    {
        if (!double.IsFinite(baseHeightM))
            throw new ArgumentOutOfRangeException(nameof(baseHeightM), "Base height must be finite [m].");
        if (!double.IsFinite(slopeX) || !double.IsFinite(slopeY))
            throw new ArgumentOutOfRangeException(nameof(slopeX), "Terrain slopes must be finite [m/m].");
        if (!double.IsFinite(frictionCoefficient) || frictionCoefficient < 0.0)
            throw new ArgumentOutOfRangeException(nameof(frictionCoefficient), "Friction coefficient must be finite and non-negative.");
        if (!double.IsFinite(rollingResistanceCoefficient) || rollingResistanceCoefficient < 0.0)
            throw new ArgumentOutOfRangeException(nameof(rollingResistanceCoefficient), "Rolling resistance must be finite and non-negative.");

        BaseHeightM = baseHeightM;
        SlopeX = slopeX;
        SlopeY = slopeY;
        FrictionCoefficient = frictionCoefficient;
        RollingResistanceCoefficient = rollingResistanceCoefficient;

        double invLen = 1.0 / Math.Sqrt(slopeX * slopeX + slopeY * slopeY + 1.0);
        _normalWorld = new Vec3(-slopeX * invLen, -slopeY * invLen, invLen);
        _slopeRad = Math.Atan(Math.Sqrt(slopeX * slopeX + slopeY * slopeY));
    }

    public static SlopedPlaneTerrainHeightField FromSlopeDegreesX(
        double slopeDegreesX,
        double frictionCoefficient = 0.75,
        double rollingResistanceCoefficient = 0.02,
        double baseHeightM = 0.0)
    {
        if (!double.IsFinite(slopeDegreesX) || Math.Abs(slopeDegreesX) >= 85.0)
            throw new ArgumentOutOfRangeException(nameof(slopeDegreesX), "Slope angle must be finite and within (-85, 85) degrees.");

        double slopeX = Math.Tan(slopeDegreesX * (Math.PI / 180.0));
        return new SlopedPlaneTerrainHeightField(baseHeightM, slopeX, 0.0, frictionCoefficient, rollingResistanceCoefficient);
    }

    public string Name => "SlopedPlaneTerrain";
    public double BaseHeightM { get; }
    public double SlopeX { get; }
    public double SlopeY { get; }
    public double FrictionCoefficient { get; }
    public double RollingResistanceCoefficient { get; }

    public TerrainSurfaceSample Sample(double worldXM, double worldYM)
    {
        if (!double.IsFinite(worldXM) || !double.IsFinite(worldYM))
            throw new ArgumentOutOfRangeException(nameof(worldXM), "Terrain query coordinates must be finite.");

        double z = BaseHeightM + SlopeX * worldXM + SlopeY * worldYM;
        return new TerrainSurfaceSample(z, _normalWorld, _slopeRad, FrictionCoefficient, RollingResistanceCoefficient);
    }
}

/// <summary>
/// Deterministic bilinearly interpolated 2D height-grid terrain field with analytical gradient normals.
/// </summary>
public sealed class GridTerrainHeightField : ITerrainHeightField
{
    private readonly double[,] _heightsM;
    private readonly int _nx;
    private readonly int _ny;

    public GridTerrainHeightField(
        double originXM,
        double originYM,
        double cellSizeM,
        double[,] heightsM,
        double frictionCoefficient = 0.65,
        double rollingResistanceCoefficient = 0.035)
    {
        ArgumentNullException.ThrowIfNull(heightsM);
        if (!double.IsFinite(originXM) || !double.IsFinite(originYM))
            throw new ArgumentOutOfRangeException(nameof(originXM), "Grid origin must be finite [m].");
        if (!double.IsFinite(cellSizeM) || cellSizeM <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(cellSizeM), "Cell size must be finite and strictly positive [m].");
        if (!double.IsFinite(frictionCoefficient) || frictionCoefficient < 0.0)
            throw new ArgumentOutOfRangeException(nameof(frictionCoefficient), "Friction coefficient must be finite and non-negative.");
        if (!double.IsFinite(rollingResistanceCoefficient) || rollingResistanceCoefficient < 0.0)
            throw new ArgumentOutOfRangeException(nameof(rollingResistanceCoefficient), "Rolling resistance must be finite and non-negative.");

        _nx = heightsM.GetLength(0);
        _ny = heightsM.GetLength(1);
        if (_nx < 2 || _ny < 2)
            throw new ArgumentException("Height grid must be at least 2x2.", nameof(heightsM));

        _heightsM = new double[_nx, _ny];
        for (int ix = 0; ix < _nx; ix++)
        {
            for (int iy = 0; iy < _ny; iy++)
            {
                double h = heightsM[ix, iy];
                if (!double.IsFinite(h))
                    throw new ArgumentException($"Height grid contains non-finite value at ({ix},{iy}).", nameof(heightsM));
                _heightsM[ix, iy] = h;
            }
        }

        OriginXM = originXM;
        OriginYM = originYM;
        CellSizeM = cellSizeM;
        FrictionCoefficient = frictionCoefficient;
        RollingResistanceCoefficient = rollingResistanceCoefficient;
    }

    public string Name => "GridTerrain";
    public double OriginXM { get; }
    public double OriginYM { get; }
    public double CellSizeM { get; }
    public double FrictionCoefficient { get; }
    public double RollingResistanceCoefficient { get; }

    public TerrainSurfaceSample Sample(double worldXM, double worldYM)
    {
        if (!double.IsFinite(worldXM) || !double.IsFinite(worldYM))
            throw new ArgumentOutOfRangeException(nameof(worldXM), "Terrain query coordinates must be finite.");

        double gx = Math.Clamp((worldXM - OriginXM) / CellSizeM, 0.0, _nx - 1.0 - 1e-12);
        double gy = Math.Clamp((worldYM - OriginYM) / CellSizeM, 0.0, _ny - 1.0 - 1e-12);

        int ix = Math.Min((int)Math.Floor(gx), _nx - 2);
        int iy = Math.Min((int)Math.Floor(gy), _ny - 2);

        double tx = gx - ix;
        double ty = gy - iy;

        double z00 = _heightsM[ix, iy];
        double z10 = _heightsM[ix + 1, iy];
        double z01 = _heightsM[ix, iy + 1];
        double z11 = _heightsM[ix + 1, iy + 1];

        double z = (1.0 - tx) * (1.0 - ty) * z00
                 + tx * (1.0 - ty) * z10
                 + (1.0 - tx) * ty * z01
                 + tx * ty * z11;

        double dzdx = (((1.0 - ty) * (z10 - z00)) + (ty * (z11 - z01))) / CellSizeM;
        double dzdy = (((1.0 - tx) * (z01 - z00)) + (tx * (z11 - z10))) / CellSizeM;

        double invLen = 1.0 / Math.Sqrt(dzdx * dzdx + dzdy * dzdy + 1.0);
        var normal = new Vec3(-dzdx * invLen, -dzdy * invLen, invLen);
        double slopeRad = Math.Atan(Math.Sqrt(dzdx * dzdx + dzdy * dzdy));

        return new TerrainSurfaceSample(z, normal, slopeRad, FrictionCoefficient, RollingResistanceCoefficient);
    }
}
