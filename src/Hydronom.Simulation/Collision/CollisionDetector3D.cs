using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;

namespace Hydronom.Simulation.Collision;

public enum ColliderShapeKind
{
    Sphere = 0,
    Capsule = 1,
    OrientedBox = 2
}

/// <summary>
/// Immutable 3D collision geometry primitive (Sphere, Capsule, or Oriented Bounding Box).
/// </summary>
public sealed record Collider3D
{
    public required string Id { get; init; }
    public required ColliderShapeKind Kind { get; init; }
    public Vec3 CenterWorldM { get; init; }
    public double RadiusM { get; init; }
    public Vec3 SegmentStartWorldM { get; init; }
    public Vec3 SegmentEndWorldM { get; init; }
    public Vec3 HalfExtentsBodyM { get; init; }
    public Orientation Orientation { get; init; } = Orientation.Zero;

    public static Collider3D Sphere(string id, Vec3 centerWorldM, double radiusM)
    {
        var c = new Collider3D
        {
            Id = id,
            Kind = ColliderShapeKind.Sphere,
            CenterWorldM = centerWorldM,
            RadiusM = radiusM
        };
        c.Validate();
        return c;
    }

    public static Collider3D Capsule(string id, Vec3 segmentStartWorldM, Vec3 segmentEndWorldM, double radiusM)
    {
        var c = new Collider3D
        {
            Id = id,
            Kind = ColliderShapeKind.Capsule,
            SegmentStartWorldM = segmentStartWorldM,
            SegmentEndWorldM = segmentEndWorldM,
            CenterWorldM = (segmentStartWorldM + segmentEndWorldM) * 0.5,
            RadiusM = radiusM
        };
        c.Validate();
        return c;
    }

    public static Collider3D OrientedBox(string id, Vec3 centerWorldM, Vec3 halfExtentsBodyM, Orientation orientation)
    {
        var c = new Collider3D
        {
            Id = id,
            Kind = ColliderShapeKind.OrientedBox,
            CenterWorldM = centerWorldM,
            HalfExtentsBodyM = halfExtentsBodyM,
            Orientation = orientation
        };
        c.Validate();
        return c;
    }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id))
            throw new ArgumentException("Collider Id is required.", nameof(Id));
        if (!IsFinite(CenterWorldM))
            throw new ArgumentException($"Collider '{Id}' CenterWorldM must be finite.", nameof(CenterWorldM));

        switch (Kind)
        {
            case ColliderShapeKind.Sphere:
                if (!double.IsFinite(RadiusM) || RadiusM <= 0.0)
                    throw new ArgumentOutOfRangeException(nameof(RadiusM), $"Sphere '{Id}' radius must be finite and positive.");
                break;

            case ColliderShapeKind.Capsule:
                if (!IsFinite(SegmentStartWorldM) || !IsFinite(SegmentEndWorldM))
                    throw new ArgumentException($"Capsule '{Id}' endpoints must be finite.", nameof(SegmentStartWorldM));
                if (!double.IsFinite(RadiusM) || RadiusM <= 0.0)
                    throw new ArgumentOutOfRangeException(nameof(RadiusM), $"Capsule '{Id}' radius must be finite and positive.");
                break;

            case ColliderShapeKind.OrientedBox:
                if (!IsFinite(HalfExtentsBodyM) || HalfExtentsBodyM.X <= 0.0 || HalfExtentsBodyM.Y <= 0.0 || HalfExtentsBodyM.Z <= 0.0)
                    throw new ArgumentOutOfRangeException(nameof(HalfExtentsBodyM), $"OBB '{Id}' half-extents must be finite and strictly positive.");
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(Kind), Kind, "Unsupported collider shape kind.");
        }
    }

    private static bool IsFinite(Vec3 v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);
}

public sealed record CollisionCheckResult(
    string ColliderAId,
    string ColliderBId,
    bool IsColliding,
    double ClearanceM,
    double PenetrationDepthM,
    Vec3 ContactPointWorldM,
    Vec3 NormalAtoBWorld);

/// <summary>
/// Analytical 3D collision &amp; clearance engine supporting Sphere, Capsule, and Oriented Bounding Box (OBB)
/// geometry with exact SAT separation for OBB–OBB and closest-point queries (HYD-F06-05).
/// </summary>
public static class CollisionDetector3D
{
    public static CollisionCheckResult Evaluate(Collider3D a, Collider3D b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        a.Validate();
        b.Validate();

        return (a.Kind, b.Kind) switch
        {
            (ColliderShapeKind.Sphere, ColliderShapeKind.Sphere) => SphereVsSphere(a, b),
            (ColliderShapeKind.Sphere, ColliderShapeKind.Capsule) => SphereVsCapsule(a, b),
            (ColliderShapeKind.Capsule, ColliderShapeKind.Sphere) => Flip(SphereVsCapsule(b, a)),
            (ColliderShapeKind.Sphere, ColliderShapeKind.OrientedBox) => SphereVsObb(a, b),
            (ColliderShapeKind.OrientedBox, ColliderShapeKind.Sphere) => Flip(SphereVsObb(b, a)),
            (ColliderShapeKind.Capsule, ColliderShapeKind.Capsule) => CapsuleVsCapsule(a, b),
            (ColliderShapeKind.OrientedBox, ColliderShapeKind.OrientedBox) => ObbVsObbSat(a, b),
            (ColliderShapeKind.Capsule, ColliderShapeKind.OrientedBox) => CapsuleVsObb(a, b),
            (ColliderShapeKind.OrientedBox, ColliderShapeKind.Capsule) => Flip(CapsuleVsObb(b, a)),
            _ => throw new NotSupportedException($"Unsupported collider pair ({a.Kind}, {b.Kind}).")
        };
    }

    private static CollisionCheckResult Flip(CollisionCheckResult r) =>
        new(
            ColliderAId: r.ColliderBId,
            ColliderBId: r.ColliderAId,
            IsColliding: r.IsColliding,
            ClearanceM: r.ClearanceM,
            PenetrationDepthM: r.PenetrationDepthM,
            ContactPointWorldM: r.ContactPointWorldM,
            NormalAtoBWorld: r.NormalAtoBWorld * -1.0);

    private static CollisionCheckResult SphereVsSphere(Collider3D a, Collider3D b)
    {
        var delta = b.CenterWorldM - a.CenterWorldM;
        double dist = delta.Length;
        var normal = dist > 1e-12 ? delta / dist : new Vec3(1.0, 0.0, 0.0);
        double signedDist = dist - (a.RadiusM + b.RadiusM);
        bool colliding = signedDist <= 0.0;
        var contact = a.CenterWorldM + normal * a.RadiusM;

        return new CollisionCheckResult(
            a.Id, b.Id, colliding,
            ClearanceM: Math.Max(0.0, signedDist),
            PenetrationDepthM: colliding ? -signedDist : 0.0,
            ContactPointWorldM: contact,
            NormalAtoBWorld: normal);
    }

    private static CollisionCheckResult SphereVsCapsule(Collider3D sphere, Collider3D capsule)
    {
        var closestOnSeg = ClosestPointOnSegment(sphere.CenterWorldM, capsule.SegmentStartWorldM, capsule.SegmentEndWorldM);
        var delta = closestOnSeg - sphere.CenterWorldM;
        double dist = delta.Length;
        var normal = dist > 1e-12 ? delta / dist : new Vec3(1.0, 0.0, 0.0);
        double signedDist = dist - (sphere.RadiusM + capsule.RadiusM);
        bool colliding = signedDist <= 0.0;
        var contact = sphere.CenterWorldM + normal * sphere.RadiusM;

        return new CollisionCheckResult(
            sphere.Id, capsule.Id, colliding,
            ClearanceM: Math.Max(0.0, signedDist),
            PenetrationDepthM: colliding ? -signedDist : 0.0,
            ContactPointWorldM: contact,
            NormalAtoBWorld: normal);
    }

    private static CollisionCheckResult SphereVsObb(Collider3D sphere, Collider3D obb)
    {
        var relWorld = sphere.CenterWorldM - obb.CenterWorldM;
        var relLocal = obb.Orientation.WorldToBody(relWorld);
        var clampedLocal = new Vec3(
            Math.Clamp(relLocal.X, -obb.HalfExtentsBodyM.X, obb.HalfExtentsBodyM.X),
            Math.Clamp(relLocal.Y, -obb.HalfExtentsBodyM.Y, obb.HalfExtentsBodyM.Y),
            Math.Clamp(relLocal.Z, -obb.HalfExtentsBodyM.Z, obb.HalfExtentsBodyM.Z));

        var closestWorld = obb.CenterWorldM + obb.Orientation.BodyToWorld(clampedLocal);
        var delta = closestWorld - sphere.CenterWorldM;
        double dist = delta.Length;

        if (dist > 1e-12)
        {
            var normal = delta / dist;
            double signedDist = dist - sphere.RadiusM;
            bool colliding = signedDist <= 0.0;
            return new CollisionCheckResult(
                sphere.Id, obb.Id, colliding,
                ClearanceM: Math.Max(0.0, signedDist),
                PenetrationDepthM: colliding ? -signedDist : 0.0,
                ContactPointWorldM: closestWorld,
                NormalAtoBWorld: normal);
        }

        // Sphere center is strictly inside the OBB: push out along nearest face normal
        double dx = obb.HalfExtentsBodyM.X - Math.Abs(relLocal.X);
        double dy = obb.HalfExtentsBodyM.Y - Math.Abs(relLocal.Y);
        double dz = obb.HalfExtentsBodyM.Z - Math.Abs(relLocal.Z);

        Vec3 localNormal;
        double facePen;
        if (dx <= dy && dx <= dz)
        {
            facePen = dx;
            localNormal = new Vec3(relLocal.X >= 0.0 ? -1.0 : 1.0, 0.0, 0.0);
        }
        else if (dy <= dz)
        {
            facePen = dy;
            localNormal = new Vec3(0.0, relLocal.Y >= 0.0 ? -1.0 : 1.0, 0.0);
        }
        else
        {
            facePen = dz;
            localNormal = new Vec3(0.0, 0.0, relLocal.Z >= 0.0 ? -1.0 : 1.0);
        }

        return new CollisionCheckResult(
            sphere.Id, obb.Id,
            IsColliding: true,
            ClearanceM: 0.0,
            PenetrationDepthM: facePen + sphere.RadiusM,
            ContactPointWorldM: sphere.CenterWorldM,
            NormalAtoBWorld: obb.Orientation.BodyToWorld(localNormal));
    }

    private static CollisionCheckResult CapsuleVsCapsule(Collider3D a, Collider3D b)
    {
        var (pA, pB) = ClosestPointsBetweenSegments(a.SegmentStartWorldM, a.SegmentEndWorldM, b.SegmentStartWorldM, b.SegmentEndWorldM);
        var delta = pB - pA;
        double dist = delta.Length;
        var normal = dist > 1e-12 ? delta / dist : new Vec3(1.0, 0.0, 0.0);
        double signedDist = dist - (a.RadiusM + b.RadiusM);
        bool colliding = signedDist <= 0.0;
        var contact = pA + normal * a.RadiusM;

        return new CollisionCheckResult(
            a.Id, b.Id, colliding,
            ClearanceM: Math.Max(0.0, signedDist),
            PenetrationDepthM: colliding ? -signedDist : 0.0,
            ContactPointWorldM: contact,
            NormalAtoBWorld: normal);
    }

    private static CollisionCheckResult CapsuleVsObb(Collider3D capsule, Collider3D obb)
    {
        // Deterministic multi-sample golden refinement along capsule spine against exact SphereVsObb
        const int initialSamples = 9;
        var seg = capsule.SegmentEndWorldM - capsule.SegmentStartWorldM;
        double bestT = 0.0;
        double bestScore = double.PositiveInfinity;

        for (int i = 0; i <= initialSamples; i++)
        {
            double t = (double)i / initialSamples;
            var s = Collider3D.Sphere(capsule.Id, capsule.SegmentStartWorldM + seg * t, capsule.RadiusM);
            var r = SphereVsObb(s, obb);
            double signedDist = r.IsColliding ? -r.PenetrationDepthM : r.ClearanceM;
            if (signedDist < bestScore)
            {
                bestScore = signedDist;
                bestT = t;
            }
        }

        double lo = Math.Max(0.0, bestT - 1.0 / initialSamples);
        double hi = Math.Min(1.0, bestT + 1.0 / initialSamples);
        const double invPhi = 0.6180339887498949;
        for (int iter = 0; iter < 24; iter++)
        {
            double m1 = hi - (hi - lo) * invPhi;
            double m2 = lo + (hi - lo) * invPhi;
            var r1 = SphereVsObb(Collider3D.Sphere(capsule.Id, capsule.SegmentStartWorldM + seg * m1, capsule.RadiusM), obb);
            var r2 = SphereVsObb(Collider3D.Sphere(capsule.Id, capsule.SegmentStartWorldM + seg * m2, capsule.RadiusM), obb);
            double d1 = r1.IsColliding ? -r1.PenetrationDepthM : r1.ClearanceM;
            double d2 = r2.IsColliding ? -r2.PenetrationDepthM : r2.ClearanceM;
            if (d1 < d2) hi = m2; else lo = m1;
        }

        double tOpt = 0.5 * (lo + hi);
        return SphereVsObb(Collider3D.Sphere(capsule.Id, capsule.SegmentStartWorldM + seg * tOpt, capsule.RadiusM), obb);
    }

    private static CollisionCheckResult ObbVsObbSat(Collider3D a, Collider3D b)
    {
        var axesA = new[]
        {
            a.Orientation.BodyToWorld(new Vec3(1, 0, 0)),
            a.Orientation.BodyToWorld(new Vec3(0, 1, 0)),
            a.Orientation.BodyToWorld(new Vec3(0, 0, 1))
        };
        var axesB = new[]
        {
            b.Orientation.BodyToWorld(new Vec3(1, 0, 0)),
            b.Orientation.BodyToWorld(new Vec3(0, 1, 0)),
            b.Orientation.BodyToWorld(new Vec3(0, 0, 1))
        };

        var delta = b.CenterWorldM - a.CenterWorldM;
        double minOverlap = double.PositiveInfinity;
        double maxGap = 0.0;
        var bestNormal = new Vec3(1.0, 0.0, 0.0);
        bool separated = false;

        void TestAxis(Vec3 rawAxis)
        {
            double len = rawAxis.Length;
            if (len < 1e-9) return;
            var axis = rawAxis / len;

            double rA = ProjectHalfExtent(a.HalfExtentsBodyM, axesA, axis);
            double rB = ProjectHalfExtent(b.HalfExtentsBodyM, axesB, axis);
            double centerDist = Math.Abs(Vec3.Dot(delta, axis));
            double gap = centerDist - (rA + rB);

            if (gap > 0.0)
            {
                separated = true;
                if (gap > maxGap)
                {
                    maxGap = gap;
                    bestNormal = Vec3.Dot(delta, axis) >= 0.0 ? axis : axis * -1.0;
                }
            }
            else if (!separated)
            {
                double overlap = -gap;
                if (overlap < minOverlap)
                {
                    minOverlap = overlap;
                    bestNormal = Vec3.Dot(delta, axis) >= 0.0 ? axis : axis * -1.0;
                }
            }
        }

        for (int i = 0; i < 3; i++) TestAxis(axesA[i]);
        for (int j = 0; j < 3; j++) TestAxis(axesB[j]);
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
                TestAxis(Vec3.Cross(axesA[i], axesB[j]));

        var midpoint = (a.CenterWorldM + b.CenterWorldM) * 0.5;
        if (separated)
        {
            return new CollisionCheckResult(a.Id, b.Id, false, ClearanceM: maxGap, PenetrationDepthM: 0.0, midpoint, bestNormal);
        }

        return new CollisionCheckResult(a.Id, b.Id, true, ClearanceM: 0.0, PenetrationDepthM: minOverlap, midpoint, bestNormal);
    }

    private static double ProjectHalfExtent(Vec3 halfExtents, Vec3[] axes, Vec3 testAxis) =>
        halfExtents.X * Math.Abs(Vec3.Dot(axes[0], testAxis)) +
        halfExtents.Y * Math.Abs(Vec3.Dot(axes[1], testAxis)) +
        halfExtents.Z * Math.Abs(Vec3.Dot(axes[2], testAxis));

    private static Vec3 ClosestPointOnSegment(Vec3 p, Vec3 a, Vec3 b)
    {
        var ab = b - a;
        double lenSq = Vec3.Dot(ab, ab);
        if (lenSq <= 1e-18) return a;
        double t = Math.Clamp(Vec3.Dot(p - a, ab) / lenSq, 0.0, 1.0);
        return a + ab * t;
    }

    private static (Vec3 PA, Vec3 PB) ClosestPointsBetweenSegments(Vec3 p1, Vec3 q1, Vec3 p2, Vec3 q2)
    {
        var d1 = q1 - p1;
        var d2 = q2 - p2;
        var r = p1 - p2;
        double a = Vec3.Dot(d1, d1);
        double e = Vec3.Dot(d2, d2);
        double f = Vec3.Dot(d2, r);
        double s, t;

        if (a <= 1e-18 && e <= 1e-18) return (p1, p2);
        if (a <= 1e-18)
        {
            s = 0.0;
            t = Math.Clamp(f / e, 0.0, 1.0);
        }
        else
        {
            double c = Vec3.Dot(d1, r);
            if (e <= 1e-18)
            {
                t = 0.0;
                s = Math.Clamp(-c / a, 0.0, 1.0);
            }
            else
            {
                double b = Vec3.Dot(d1, d2);
                double denom = a * e - b * b;
                s = denom > 1e-18 ? Math.Clamp((b * f - c * e) / denom, 0.0, 1.0) : 0.0;
                t = (b * s + f) / e;
                if (t < 0.0)
                {
                    t = 0.0;
                    s = Math.Clamp(-c / a, 0.0, 1.0);
                }
                else if (t > 1.0)
                {
                    t = 1.0;
                    s = Math.Clamp((b - c) / a, 0.0, 1.0);
                }
            }
        }

        return (p1 + d1 * s, p2 + d2 * t);
    }
}

/// <summary>
/// Deterministic obstacle collision world for vehicle clearance and contact event recording.
/// </summary>
public sealed class CollisionWorld3D
{
    private readonly SortedDictionary<string, Collider3D> _obstacles = new(StringComparer.Ordinal);

    public int ObstacleCount => _obstacles.Count;

    public void AddObstacle(Collider3D obstacle)
    {
        ArgumentNullException.ThrowIfNull(obstacle);
        obstacle.Validate();
        if (!_obstacles.TryAdd(obstacle.Id, obstacle))
            throw new InvalidOperationException($"Duplicate obstacle collider Id '{obstacle.Id}'.");
    }

    public IReadOnlyList<CollisionCheckResult> EvaluateAll(Collider3D vehicleCollider)
    {
        ArgumentNullException.ThrowIfNull(vehicleCollider);
        vehicleCollider.Validate();
        return _obstacles.Values.Select(obs => CollisionDetector3D.Evaluate(vehicleCollider, obs)).ToArray();
    }

    public IReadOnlyList<CollisionCheckResult> DetectContacts(Collider3D vehicleCollider) =>
        EvaluateAll(vehicleCollider).Where(r => r.IsColliding).ToArray();

    public double ComputeMinimumClearanceM(Collider3D vehicleCollider)
    {
        var results = EvaluateAll(vehicleCollider);
        if (results.Count == 0) return double.PositiveInfinity;
        return results.Min(r => r.IsColliding ? -r.PenetrationDepthM : r.ClearanceM);
    }
}
