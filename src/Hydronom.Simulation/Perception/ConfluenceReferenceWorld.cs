using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Perception.World;

namespace Hydronom.Simulation.Perception;

public sealed record WorldObstacleBox(
    string Id,
    Vec3 MinWorld,
    Vec3 MaxWorld,
    WorldSurfaceMaterial Material,
    double Reflectivity01,
    bool IsBridgeDeck = false,
    bool IsTunnel = false);

public sealed record WorldEnvironmentZone(
    string Id,
    Vec3 CenterWorld,
    double RadiusM,
    double ForestCanopyDensity01 = 0.0,
    double RainRateMmPerHr = 0.0,
    double FogVisibilityM = 10_000.0,
    double AmbientLightLux = 40_000.0,
    double WaterTurbidityNtu = 5.0);

/// <summary>
/// P13 Section 3 &amp; 16: 12 x 12 km procedural Operation Confluence reference world implementing
/// <see cref="IWorldGeometryQuery"/> with mountains, valleys, dense forests, settlements, branching river,
/// bridge + underwater piers, tunnel, underwater obstacles, floating debris, moving civil boat,
/// all 11 SAR object categories, and rain/fog zones.
/// </summary>
public sealed class ConfluenceReferenceWorld : IWorldGeometryQuery
{
    private readonly List<WorldObstacleBox> _boxes = new();
    private readonly List<WorldEnvironmentZone> _zones = new();
    private readonly List<WorldDetectableObject> _objects = new();

    public string WorldId { get; }
    public double WorldSpanMetersX => 12_000.0;
    public double WorldSpanMetersY => 12_000.0;

    public double GlobalRainRateMmPerHr { get; set; } = 0.0;
    public double GlobalFogVisibilityM { get; set; } = 10_000.0;
    public double GlobalAmbientLightLux { get; set; } = 45_000.0;
    public double GlobalWaterTurbidityNtu { get; set; } = 4.0;
    public double GlobalAmbientTemperatureC { get; set; } = 18.0;

    public ConfluenceReferenceWorld(string worldId = "operation_confluence_ref_12km")
    {
        WorldId = worldId;
        PopulateDefaultConfluenceFeatures();
    }

    public void AddBoxObstacle(WorldObstacleBox box) => _boxes.Add(box);
    public void AddEnvironmentZone(WorldEnvironmentZone zone) => _zones.Add(zone);
    public void AddDetectableObject(WorldDetectableObject obj) => _objects.Add(obj);
    public IReadOnlyList<WorldDetectableObject> AllObjects => _objects;

    public double GetTerrainHeightM(double x, double y)
    {
        // Branching river valley running along X with secondary tributary joining around x = 0, y = 0
        double mainRiverCenterY = 120.0 * Math.Sin(x / 900.0);
        double distMain = Math.Abs(y - mainRiverCenterY);

        double tribCenterY = x > -200 ? 0.45 * (x + 200) : double.PositiveInfinity;
        double distTrib = Math.Abs(y - tribCenterY);
        double riverDist = Math.Min(distMain, distTrib);

        // Inside river channel: submerged river bed (-12 m deepest in center, sloping to 0 at bank 65 m)
        if (riverDist < 65.0)
        {
            double u = riverDist / 65.0;
            return -12.0 * (1.0 - u * u);
        }

        // Mountain ridges flanking north (y > 400) and south (y < -400) creating a genuine mountain valley
        double valleyDist = riverDist - 65.0;
        double gentleBank = Math.Min(12.0, valleyDist * 0.04);
        double mountainRidge = 0.0;
        if (Math.Abs(y) > 350.0)
        {
            double m = (Math.Abs(y) - 350.0) / 800.0;
            mountainRidge = 320.0 * (1.0 - Math.Exp(-m * m)) * (0.75 + 0.25 * Math.Cos(x / 600.0));
        }

        // Dedicated steep mountain peak near (1200, 900) for mountain-shadow comm/GNSS testing
        double dxPeak = x - 1200.0, dyPeak = y - 900.0;
        double peak = 420.0 * Math.Exp(-(dxPeak * dxPeak + dyPeak * dyPeak) / (2.0 * 350.0 * 350.0));

        return gentleBank + mountainRidge + peak;
    }

    public WaterColumnSample GetWaterColumn(double x, double y)
    {
        double bedZ = GetTerrainHeightM(x, y);
        const double surfaceZ = 0.0;
        if (bedZ < surfaceZ - 0.05)
        {
            return new WaterColumnSample(
                IsInWater: true,
                WaterSurfaceZ: surfaceZ,
                BedElevationZ: bedZ,
                WaterDepthM: surfaceZ - bedZ,
                CurrentVelocityWorldMps: new Vec3(0.85, 0.12, 0.0));
        }

        return new WaterColumnSample(false, surfaceZ, bedZ, 0.0, Vec3.Zero);
    }

    public SkyVisibilitySample GetSkyVisibility(Vec3 positionWorld)
    {
        var water = GetWaterColumn(positionWorld.X, positionWorld.Y);
        double submergedDepth = water.IsInWater && positionWorld.Z < water.WaterSurfaceZ
            ? water.WaterSurfaceZ - positionWorld.Z
            : 0.0;

        bool underBridge = false;
        bool inTunnel = false;
        foreach (var b in _boxes)
        {
            bool withinXy = positionWorld.X >= b.MinWorld.X && positionWorld.X <= b.MaxWorld.X &&
                            positionWorld.Y >= b.MinWorld.Y && positionWorld.Y <= b.MaxWorld.Y;
            if (!withinXy) continue;
            if (b.IsTunnel && positionWorld.Z <= b.MaxWorld.Z && positionWorld.Z >= b.MinWorld.Z - 2.0)
                inTunnel = true;
            if (b.IsBridgeDeck && positionWorld.Z < b.MinWorld.Z)
                underBridge = true;
        }

        double canopy = 0.0;
        foreach (var z in _zones)
        {
            double d = Math.Sqrt(Math.Pow(positionWorld.X - z.CenterWorld.X, 2) + Math.Pow(positionWorld.Y - z.CenterWorld.Y, 2));
            if (d <= z.RadiusM && z.ForestCanopyDensity01 > canopy)
                canopy = z.ForestCanopyDensity01;
        }

        // Physical terrain horizon elevation mask in 8 compass directions
        double maxElevDeg = 0.0;
        double sumElevSin = 0.0;
        for (int k = 0; k < 8; k++)
        {
            double ang = k * Math.PI / 4.0;
            double bestDirDeg = 0.0;
            foreach (double r in new[] { 150.0, 400.0, 900.0 })
            {
                double hx = positionWorld.X + r * Math.Cos(ang);
                double hy = positionWorld.Y + r * Math.Sin(ang);
                double dz = GetTerrainHeightM(hx, hy) - positionWorld.Z;
                if (dz > 0)
                {
                    double deg = Math.Atan2(dz, r) * 180.0 / Math.PI;
                    if (deg > bestDirDeg) bestDirDeg = deg;
                }
            }
            if (bestDirDeg > maxElevDeg) maxElevDeg = bestDirDeg;
            sumElevSin += Math.Sin(bestDirDeg * Math.PI / 180.0);
        }

        double skyView = Math.Clamp(1.0 - (sumElevSin / 8.0) - canopy * 0.55, 0.0, 1.0);
        if (inTunnel || submergedDepth > 0.25) skyView = 0.0;
        else if (underBridge) skyView = Math.Min(skyView, 0.12);

        return new SkyVisibilitySample(skyView, maxElevDeg, underBridge, inTunnel, canopy, submergedDepth);
    }

    public LocalWeatherSample GetLocalWeather(Vec3 positionWorld, double simTimeSeconds)
    {
        double rain = GlobalRainRateMmPerHr;
        double fog = GlobalFogVisibilityM;
        double lux = GlobalAmbientLightLux;
        double turb = GlobalWaterTurbidityNtu;

        foreach (var z in _zones)
        {
            double d = Math.Sqrt(Math.Pow(positionWorld.X - z.CenterWorld.X, 2) + Math.Pow(positionWorld.Y - z.CenterWorld.Y, 2));
            if (d <= z.RadiusM)
            {
                rain = Math.Max(rain, z.RainRateMmPerHr);
                fog = Math.Min(fog, z.FogVisibilityM);
                lux = Math.Min(lux, z.AmbientLightLux);
                turb = Math.Max(turb, z.WaterTurbidityNtu);
            }
        }

        return new LocalWeatherSample(rain, fog, lux, WindSpeedMps: 4.5, turb, GlobalAmbientTemperatureC);
    }

    public WorldRayHit RayCast(
        Vec3 originWorld,
        Vec3 unitDirectionWorld,
        double maxRangeM,
        bool includeWaterSurface = false,
        bool includeUnderwaterOnly = false)
    {
        double mag = unitDirectionWorld.Length;
        if (!double.IsFinite(mag) || mag < 1e-9 || maxRangeM <= 0.0)
            return WorldRayHit.Miss;

        var dir = unitDirectionWorld / mag;
        var best = WorldRayHit.Miss;

        // 1. Box obstacles (bridges, bridge piers, buildings, tunnels)
        foreach (var b in _boxes)
        {
            if (includeUnderwaterOnly && b.MinWorld.Z >= 0.0)
                continue;
            if (IntersectRayAabb(originWorld, dir, b.MinWorld, b.MaxWorld, maxRangeM, out double tHit, out var normal) &&
                tHit < best.DistanceM)
            {
                best = new WorldRayHit(true, tHit, originWorld + dir * tHit, normal, b.Material, b.Reflectivity01, b.Id);
            }
        }

        // 2. Detectable objects (bounding sphere intersection)
        foreach (var obj in _objects)
        {
            if (includeUnderwaterOnly && !obj.IsSubmerged)
                continue;
            if (IntersectRaySphere(originWorld, dir, obj.CenterWorld, obj.BoundingRadiusM, maxRangeM, out double tHit) &&
                tHit < best.DistanceM)
            {
                var pt = originWorld + dir * tHit;
                var norm = (pt - obj.CenterWorld).Length > 1e-6 ? (pt - obj.CenterWorld) / (pt - obj.CenterWorld).Length : new Vec3(0, 0, 1);
                best = new WorldRayHit(true, tHit, pt, norm, obj.Material, Math.Clamp(obj.OpticalContrast01, 0.2, 0.95), obj.SimulationTruthId);
            }
        }

        // 3. Water surface intersection (z = 0) if requested
        if (includeWaterSurface && Math.Abs(dir.Z) > 1e-6)
        {
            double tWater = (0.0 - originWorld.Z) / dir.Z;
            if (tWater > 0.05 && tWater < best.DistanceM && tWater <= maxRangeM)
            {
                var pt = originWorld + dir * tWater;
                if (GetWaterColumn(pt.X, pt.Y).IsInWater)
                    best = new WorldRayHit(true, tWater, pt, new Vec3(0, 0, originWorld.Z >= 0 ? 1 : -1), WorldSurfaceMaterial.Water, 0.15, "water_surface");
            }
        }

        // 4. Terrain / river bed heightfield marching with bisection refinement
        double marchLimit = Math.Min(maxRangeM, best.Hit ? best.DistanceM : maxRangeM);
        double step = Math.Clamp(marchLimit / 120.0, 0.5, 4.0);
        double prevT = 0.0;
        double prevClear = originWorld.Z - GetTerrainHeightM(originWorld.X, originWorld.Y);
        if (prevClear < 0.0 && !includeUnderwaterOnly)
        {
            best = new WorldRayHit(true, 0.05, originWorld, EstimateTerrainNormal(originWorld.X, originWorld.Y), WorldSurfaceMaterial.Rock, 0.45, "terrain");
            return best;
        }

        for (double t = step; t <= marchLimit; t += step)
        {
            var pt = originWorld + dir * t;
            double clear = pt.Z - GetTerrainHeightM(pt.X, pt.Y);
            if (prevClear >= 0.0 && clear <= 0.0)
            {
                double lo = prevT, hi = t;
                for (int it = 0; it < 6; it++)
                {
                    double mid = 0.5 * (lo + hi);
                    var mp = originWorld + dir * mid;
                    if (mp.Z - GetTerrainHeightM(mp.X, mp.Y) <= 0.0) hi = mid; else lo = mid;
                }
                double tTerrain = hi;
                if (tTerrain < best.DistanceM)
                {
                    var hitPt = originWorld + dir * tTerrain;
                    var mat = hitPt.Z < -0.1 ? WorldSurfaceMaterial.Soil : (hitPt.Z > 80.0 ? WorldSurfaceMaterial.Rock : WorldSurfaceMaterial.Soil);
                    best = new WorldRayHit(true, tTerrain, hitPt, EstimateTerrainNormal(hitPt.X, hitPt.Y), mat, 0.45, "terrain");
                }
                break;
            }
            prevT = t;
            prevClear = clear;
        }

        return best;
    }

    public IReadOnlyList<WorldDetectableObject> QueryObjectsInRadius(Vec3 centerWorld, double radiusM, double simTimeSeconds)
    {
        var list = new List<WorldDetectableObject>();
        double r2 = radiusM * radiusM;
        foreach (var obj in _objects)
        {
            var movedCenter = obj.CenterWorld + obj.VelocityWorld * simTimeSeconds;
            var d = movedCenter - centerWorld;
            if (d.X * d.X + d.Y * d.Y + d.Z * d.Z <= r2)
                list.Add(obj with { CenterWorld = movedCenter });
        }
        return list;
    }

    public CommPathGeographyEvaluation EvaluateCommPath(Vec3 fromWorld, Vec3 toWorld, string medium, double simTimeSeconds)
    {
        var delta = toWorld - fromWorld;
        double dist = delta.Length;
        bool isWater = string.Equals(medium, "water", StringComparison.OrdinalIgnoreCase);

        bool fromSubmerged = fromWorld.Z < -0.35;
        bool toSubmerged = toWorld.Z < -0.35;

        if (!isWater && (fromSubmerged || toSubmerged))
        {
            return new CommPathGeographyEvaluation(medium, false, "SUBMERGED_RF_BLOCKED", dist, 120.0, 0.0, 0.0, 0.0, false, true);
        }
        if (isWater && (fromWorld.Z > 0.30 || toWorld.Z > 0.30))
        {
            return new CommPathGeographyEvaluation(medium, false, "ACOUSTIC_IN_AIR_BLOCKED", dist, 120.0, 0.0, 0.0, 0.0, false, true);
        }

        var fromSky = GetSkyVisibility(fromWorld);
        var toSky = GetSkyVisibility(toWorld);
        bool underBridge = fromSky.UnderBridge || toSky.UnderBridge;

        // Terrain / structure line-of-sight check along chord
        bool losBlocked = false;
        string blockReason = "CLEAR";
        double extraLossDb = 0.0;
        double canopyM = 0.0;

        if (dist > 1.0)
        {
            var dir = delta / dist;
            var hit = RayCast(fromWorld + dir * 0.5, dir, dist - 1.0, includeWaterSurface: false, includeUnderwaterOnly: isWater);
            if (hit.Hit && hit.DistanceM < dist - 1.5)
            {
                losBlocked = true;
                blockReason = hit.Material == WorldSurfaceMaterial.Rock
                    ? "MOUNTAIN_TERRAIN_BLOCKED"
                    : hit.Material == WorldSurfaceMaterial.ConcreteBridge
                        ? "BRIDGE_STRUCTURE_BLOCKED"
                        : "TERRAIN_OR_OBSTACLE_BLOCKED";
                extraLossDb += 45.0;
            }

            // Sample forest canopy & valley shadow along 10 chord segments
            int samples = 10;
            for (int i = 1; i < samples; i++)
            {
                var pt = fromWorld + delta * (i / (double)samples);
                var sky = GetSkyVisibility(pt);
                if (sky.ForestCanopyDensity01 > 0.1 && pt.Z < GetTerrainHeightM(pt.X, pt.Y) + 25.0)
                    canopyM += (dist / samples) * sky.ForestCanopyDensity01;
            }
            if (canopyM > 1.0 && !isWater)
            {
                extraLossDb += Math.Min(25.0, canopyM * 0.08);
                if (!losBlocked) blockReason = "FOREST_CANOPY_ATTENUATED";
            }
        }

        if (underBridge && !isWater)
        {
            extraLossDb += 18.0;
            if (!losBlocked) blockReason = "UNDER_BRIDGE_ATTENUATED";
        }
        else if (!losBlocked && !isWater && (fromSky.HorizonElevationMaskDeg > 25.0 || toSky.HorizonElevationMaskDeg > 25.0))
        {
            extraLossDb += 8.0;
            blockReason = "VALLEY_SHADOW_ATTENUATED";
        }

        double propDelay = isWater ? dist / 1500.0 : dist / 299_792_458.0;
        double quality = losBlocked ? 0.02 : Math.Clamp(Math.Exp(-extraLossDb / 22.0), 0.05, 1.0);

        return new CommPathGeographyEvaluation(
            medium, !losBlocked, blockReason, dist, extraLossDb, quality, propDelay, canopyM, underBridge, false);
    }

    private Vec3 EstimateTerrainNormal(double x, double y)
    {
        const double h = 1.0;
        double dzdx = (GetTerrainHeightM(x + h, y) - GetTerrainHeightM(x - h, y)) / (2.0 * h);
        double dzdy = (GetTerrainHeightM(x, y + h) - GetTerrainHeightM(x, y - h)) / (2.0 * h);
        var n = new Vec3(-dzdx, -dzdy, 1.0);
        return n / n.Length;
    }

    private static bool IntersectRayAabb(Vec3 origin, Vec3 dir, Vec3 min, Vec3 max, double maxDist, out double tHit, out Vec3 normal)
    {
        tHit = 0;
        normal = new Vec3(0, 0, 1);
        double tMin = 0.001, tMax = maxDist;
        int hitAxis = -1;
        double hitSign = 1.0;

        for (int axis = 0; axis < 3; axis++)
        {
            double o = axis == 0 ? origin.X : axis == 1 ? origin.Y : origin.Z;
            double d = axis == 0 ? dir.X : axis == 1 ? dir.Y : dir.Z;
            double bMin = axis == 0 ? min.X : axis == 1 ? min.Y : min.Z;
            double bMax = axis == 0 ? max.X : axis == 1 ? max.Y : max.Z;

            if (Math.Abs(d) < 1e-9)
            {
                if (o < bMin || o > bMax) return false;
            }
            else
            {
                double inv = 1.0 / d;
                double t1 = (bMin - o) * inv;
                double t2 = (bMax - o) * inv;
                double sign = -1.0;
                if (t1 > t2) { (t1, t2) = (t2, t1); sign = 1.0; }
                if (t1 > tMin) { tMin = t1; hitAxis = axis; hitSign = sign; }
                if (t2 < tMax) tMax = t2;
                if (tMin > tMax) return false;
            }
        }

        if (tMin > maxDist || tMin <= 0.0) return false;
        tHit = tMin;
        normal = hitAxis switch
        {
            0 => new Vec3(hitSign, 0, 0),
            1 => new Vec3(0, hitSign, 0),
            _ => new Vec3(0, 0, hitSign)
        };
        return true;
    }

    private static bool IntersectRaySphere(Vec3 origin, Vec3 dir, Vec3 center, double radius, double maxDist, out double tHit)
    {
        tHit = 0;
        var oc = origin - center;
        double b = oc.X * dir.X + oc.Y * dir.Y + oc.Z * dir.Z;
        double c = (oc.X * oc.X + oc.Y * oc.Y + oc.Z * oc.Z) - radius * radius;
        double disc = b * b - c;
        if (disc < 0) return false;
        double sqrtD = Math.Sqrt(disc);
        double t = -b - sqrtD;
        if (t < 0.05) t = -b + sqrtD;
        if (t < 0.05 || t > maxDist) return false;
        tHit = t;
        return true;
    }

    private void PopulateDefaultConfluenceFeatures()
    {
        // Damaged river bridge at x = 400..420 spanning river y = -90..+90 (deck z = 8..11m) + 2 submerged bridge piers!
        _boxes.Add(new WorldObstacleBox("confluence_bridge_deck", new Vec3(400, -90, 8.0), new Vec3(420, 90, 11.0), WorldSurfaceMaterial.ConcreteBridge, 0.65, IsBridgeDeck: true));
        _boxes.Add(new WorldObstacleBox("confluence_bridge_pier_south", new Vec3(405, -25, -12.0), new Vec3(415, -15, 8.0), WorldSurfaceMaterial.ConcreteBridge, 0.70));
        _boxes.Add(new WorldObstacleBox("confluence_bridge_pier_north", new Vec3(405, 15, -12.0), new Vec3(415, 25, 8.0), WorldSurfaceMaterial.ConcreteBridge, 0.70));

        // Road tunnel through hillside at x = -800..-700, y = -260..-240
        _boxes.Add(new WorldObstacleBox("confluence_tunnel", new Vec3(-800, -260, 4.0), new Vec3(-700, -240, 14.0), WorldSurfaceMaterial.ConcreteBridge, 0.50, IsTunnel: true));

        // Settlement building near riverbank
        _boxes.Add(new WorldObstacleBox("settlement_bldg_1", new Vec3(100, -180, 0.0), new Vec3(125, -155, 14.0), WorldSurfaceMaterial.Building, 0.60));

        // Dense forest zone & Foggy river zone
        _zones.Add(new WorldEnvironmentZone("dense_forest_north", new Vec3(-300, 260, 0), RadiusM: 220.0, ForestCanopyDensity01: 0.85, RainRateMmPerHr: 5.0, FogVisibilityM: 250.0, AmbientLightLux: 6_000.0));
        _zones.Add(new WorldEnvironmentZone("foggy_river_basin", new Vec3(800, 40, 0), RadiusM: 300.0, ForestCanopyDensity01: 0.0, RainRateMmPerHr: 18.0, FogVisibilityM: 45.0, AmbientLightLux: 8_000.0, WaterTurbidityNtu: 22.0));

        // Representative SAR targets covering all 11 Operation Confluence categories
        _objects.Add(new WorldDetectableObject("truth_human_1", WorldSarObjectCategory.Human, new Vec3(180, 20, 0.4), Vec3.Zero, 0.6, 1.7, WorldSurfaceMaterial.HumanTarget, 0.75, ThermalDeltaC: 16.0, AcousticTargetStrengthDb: -22, IsSubmerged: false));
        _objects.Add(new WorldDetectableObject("truth_distress_1", WorldSarObjectCategory.DistressSignal, new Vec3(185, 22, 0.6), Vec3.Zero, 0.5, 0.5, WorldSurfaceMaterial.HighVisibilitySafetyGear, 0.95, ThermalDeltaC: 25.0, AcousticTargetStrengthDb: -25, IsSubmerged: false));
        _objects.Add(new WorldDetectableObject("truth_lifebuoy_1", WorldSarObjectCategory.Lifebuoy, new Vec3(220, -10, 0.2), new Vec3(0.4, 0.0, 0.0), 0.45, 0.25, WorldSurfaceMaterial.HighVisibilitySafetyGear, 0.90, ThermalDeltaC: 1.5, AcousticTargetStrengthDb: -20, IsSubmerged: false));
        _objects.Add(new WorldDetectableObject("truth_debris_1", WorldSarObjectCategory.FloatingDebris, new Vec3(260, 5, 0.3), new Vec3(0.5, 0.05, 0.0), 1.8, 0.6, WorldSurfaceMaterial.FloatingDebris, 0.45, ThermalDeltaC: 0.5, AcousticTargetStrengthDb: -12, IsSubmerged: false));
        _objects.Add(new WorldDetectableObject("truth_boat_1", WorldSarObjectCategory.CivilBoat, new Vec3(320, -15, 0.8), new Vec3(-1.2, 0.1, 0.0), 3.2, 1.8, WorldSurfaceMaterial.MetalHull, 0.82, ThermalDeltaC: 10.0, AcousticTargetStrengthDb: -4, IsSubmerged: false));
        _objects.Add(new WorldDetectableObject("truth_submerged_1", WorldSarObjectCategory.SubmergedObject, new Vec3(360, 45, -6.5), Vec3.Zero, 1.6, 1.4, WorldSurfaceMaterial.SubmergedStructure, 0.30, ThermalDeltaC: 0.2, AcousticTargetStrengthDb: -6, IsSubmerged: true));
        _objects.Add(new WorldDetectableObject("truth_damaged_bridge", WorldSarObjectCategory.DamagedBridge, new Vec3(410, 0, 9.5), Vec3.Zero, 10.0, 4.0, WorldSurfaceMaterial.ConcreteBridge, 0.70, ThermalDeltaC: 2.0, AcousticTargetStrengthDb: 0, IsSubmerged: false));
        _objects.Add(new WorldDetectableObject("truth_blocked_road", WorldSarObjectCategory.BlockedRoad, new Vec3(-120, -150, 5.0), Vec3.Zero, 4.0, 2.0, WorldSurfaceMaterial.LandslideSoil, 0.55, ThermalDeltaC: 1.0, AcousticTargetStrengthDb: -15, IsSubmerged: false));
        _objects.Add(new WorldDetectableObject("truth_landslide", WorldSarObjectCategory.LandslideZone, new Vec3(-150, -180, 10.0), Vec3.Zero, 14.0, 4.0, WorldSurfaceMaterial.LandslideSoil, 0.50, ThermalDeltaC: 1.0, AcousticTargetStrengthDb: -10, IsSubmerged: false));
        _objects.Add(new WorldDetectableObject("truth_safe_shore", WorldSarObjectCategory.SafeShore, new Vec3(50, -72, 1.0), Vec3.Zero, 8.0, 1.0, WorldSurfaceMaterial.Soil, 0.65, ThermalDeltaC: 0.5, AcousticTargetStrengthDb: -15, IsSubmerged: false));
        _objects.Add(new WorldDetectableObject("truth_traversable", WorldSarObjectCategory.TraversableTerrain, new Vec3(-50, -120, 3.0), Vec3.Zero, 10.0, 0.5, WorldSurfaceMaterial.Soil, 0.60, ThermalDeltaC: 0.5, AcousticTargetStrengthDb: -15, IsSubmerged: false));
    }
}
