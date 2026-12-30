namespace Hydronom.Core.Control.Degraded;

/// <summary>Something to keep away from, with its course. The radius holds both hulls.</summary>
public readonly record struct PlanarThreat(double X, double Y, double Vx, double Vy, double RadiusM);

/// <param name="ClearanceM">Least distance to a threat on the way that was found. Null without threats.</param>
/// <param name="OffM">Mean distance to the wanted place on that way.</param>
public sealed record DegradedPlan(double ForceX, double ForceY, double MomentNm, double? ClearanceM, double OffM, PlanarState End);

/// <summary>
/// Drives a hull that cannot be steered any more, because too few thrusters work to push and to turn it independently. It searches thrust sequences of the
/// remaining thrusters with the equations of the hull, and orders only what they can give. It keeps away from what comes near first, then near a place.
/// The search draws its samples from a fixed seed: the same state gives the same answer.
/// </summary>
public sealed class DegradedMotionPlanner
{
    public const double HorizonS = 16, SegmentS = 0.5, WantedClearanceM = 6;
    /// <summary>
    /// How far ahead the drift is followed beyond the searched way. Such a hull gains a few metres to the side in the time in which wind and current carry it
    /// far, so what lies on its drift must be cleared long before it is near. Boats change their course, so they are followed for a shorter time.
    /// </summary>
    public const double DriftAheadS = 150, BoatAheadS = 45;
    private const double StepS = 0.1, DriftClearanceM = 8;
    private const int Segments = (int)(HorizonS / SegmentS), Samples = 56, Elite = 8, Rounds = 4, StepsPerSegment = (int)(SegmentS / StepS);
    private readonly PlanarHull _hull;
    private readonly LevelThruster[] _thrusters;
    private readonly double[] _mean, _spread, _trial, _given, _now;
    private readonly double[][] _samples;
    private Random _random = new(1);
    private double _at = double.NegativeInfinity;

    public DegradedMotionPlanner(PlanarHull hull, IReadOnlyList<LevelThruster> thrusters)
    {
        ArgumentNullException.ThrowIfNull(hull);
        ArgumentNullException.ThrowIfNull(thrusters);
        if (!hull.IsKnown) throw new ArgumentException("The hull lacks mass or drag", nameof(hull));
        (_hull, _thrusters) = (hull, [.. thrusters]);
        int n = _thrusters.Length * Segments;
        (_mean, _spread, _trial) = (new double[n], new double[n], new double[n]);
        (_given, _now) = (new double[_thrusters.Length], new double[_thrusters.Length]);
        _samples = [.. Enumerable.Range(0, Samples).Select(_ => new double[n])];
    }

    /// <summary>
    /// How fast the thrust of each drive may change. Whoever orders the thrust limits the change of force and moment. A plan that knew nothing of it would count on
    /// a push that comes more than a second later, and force and moment, limited each on its own, would no longer fit the drive that is left.
    /// </summary>
    public double ThrustPerS { get; set; } = double.PositiveInfinity;

    /// <summary>Moves the orders of the drives towards the plan for one control step and gives the force and the moment of them.</summary>
    public (double ForceX, double ForceY, double MomentNm) Advance(double dt, double[] shares)
    {
        double fx = 0, fy = 0, m = 0;
        for (int j = 0; j < _thrusters.Length; j++)
        {
            _given[j] = Towards(_given[j], _mean[j], ThrustPerS * dt);
            fx += shares[j] * _given[j] * _thrusters[j].DirX;
            fy += shares[j] * _given[j] * _thrusters[j].DirY;
            m += shares[j] * _given[j] * _thrusters[j].ArmM;
        }
        return (fx, fy, m);
    }

    private static double Towards(double from, double to, double most) => Math.Abs(to - from) <= most ? to : from + Math.CopySign(most, to - from);

    /// <summary>Forgets the last plan. Called when the fault begins, so an old plan does not lead the search.</summary>
    /// <param name="given">What the drives are told at this moment. Empty counts as nothing.</param>
    public void Reset(ReadOnlySpan<double> given = default)
    {
        Array.Clear(_given);
        if (given.Length == _given.Length) given.CopyTo(_given);
        _at = double.NegativeInfinity;
        _random = new Random(1);
    }

    /// <summary>Way and value of one thrust sequence. Lower is better.</summary>
    private double Cost(double[] thrust, in PlanarState start, double goalX, double goalY, ReadOnlySpan<PlanarThreat> threats, double[] shares, in PlanarDisturbance d,
        out double clearance, out double off, out PlanarState end)
    {
        var s = start;
        double cost = 0, sumOff = 0;
        clearance = double.PositiveInfinity;
        Array.Copy(_given, _now, _now.Length);
        for (int k = 0; k < Segments; k++)
        {
            double effort = 0;
            for (int j = 0; j < _thrusters.Length; j++) effort += Math.Abs(thrust[k * _thrusters.Length + j]);
            s = Segment(s, thrust.AsSpan(k * _thrusters.Length, _thrusters.Length), shares, d);
            double t = (k + 1) * SegmentS, away = Math.Sqrt((s.X - goalX) * (s.X - goalX) + (s.Y - goalY) * (s.Y - goalY));
            sumOff += away;
            cost += away + 0.002 * effort;
            foreach (var o in threats)
            {
                double dx = o.X + o.Vx * t - s.X, dy = o.Y + o.Vy * t - s.Y, gap = Math.Sqrt(dx * dx + dy * dy) - o.RadiusM;
                clearance = Math.Min(clearance, gap);
                if (gap < WantedClearanceM) cost += 4 * (WantedClearanceM - gap) * (WantedClearanceM - gap) + (gap < 0 ? 2000 : 0);
            }
        }
        (off, end) = (sumOff / Segments, s);
        // Wind carries a hull more along its length than across it. The heading at the end of the way so chooses where the drift goes, and it costs hardly any thrust.
        double beyond = 0;
        var (driftX, driftY) = threats.IsEmpty ? default : DriftOf(s, d);
        foreach (var o in threats)
        {
            double t = HorizonS, x = o.X + o.Vx * t - s.X, y = o.Y + o.Vy * t - s.Y, vx = o.Vx - driftX, vy = o.Vy - driftY, v2 = vx * vx + vy * vy;
            double least = v2 < 1e-4 ? 0 : Math.Clamp(-(x * vx + y * vy) / v2, 0, o.Vx == 0 && o.Vy == 0 ? DriftAheadS : BoatAheadS);
            double gap = Math.Sqrt((x + vx * least) * (x + vx * least) + (y + vy * least) * (y + vy * least)) - o.RadiusM;
            if (gap < DriftClearanceM) beyond = Math.Max(beyond, 8 * (DriftClearanceM - gap) * (DriftClearanceM - gap));
        }
        cost += beyond;
        // The least distance counts by itself as well: a boat that passes quickly would weigh little in the sum.
        return cost + (clearance < WantedClearanceM ? 60 * (WantedClearanceM - clearance) * (WantedClearanceM - clearance) : 0);
    }

    /// <summary>One piece of the plan. The thrust of each drive goes from what it has now, in <see cref="_now"/>, to what is wanted as fast as it may.</summary>
    private PlanarState Segment(PlanarState s, ReadOnlySpan<double> wanted, double[] shares, in PlanarDisturbance d)
    {
        double most = ThrustPerS * StepS;
        for (int i = 0; i < StepsPerSegment; i++)
        {
            double fx = 0, fy = 0, m = 0;
            for (int j = 0; j < _thrusters.Length; j++)
            {
                double given = shares[j] * (_now[j] = Towards(_now[j], wanted[j], most));
                fx += given * _thrusters[j].DirX;
                fy += given * _thrusters[j].DirY;
                m += given * _thrusters[j].ArmM;
            }
            s = _hull.Step(s, fx, fy, m, d, StepS);
        }
        return s;
    }

    /// <summary>Speed over ground at which wind, current and stuck drives carry the hull when nothing else pushes it: where drag and push are equal, with the heading it has.</summary>
    public (double X, double Y) DriftOf(in PlanarState state, in PlanarDisturbance disturbance)
    {
        // The turn that is left dies away with the drag of the hull.
        var (sin, cos) = Math.SinCos(state.Yaw + state.Rate * _hull.InertiaKgM2 / (_hull.YawLinear + _hull.YawQuadratic * Math.Abs(state.Rate)));
        double u = SpeedAt(cos * disturbance.WorldX + sin * disturbance.WorldY + disturbance.BodyX, _hull.SurgeLinear, _hull.SurgeQuadratic),
            v = SpeedAt(-sin * disturbance.WorldX + cos * disturbance.WorldY + disturbance.BodyY, _hull.SwayLinear, _hull.SwayQuadratic);
        return (cos * u - sin * v, sin * u + cos * v);
    }

    private static double SpeedAt(double force, double linear, double quadratic)
    {
        double f = Math.Abs(force);
        return Math.CopySign(quadratic < 1e-9 ? f / linear : (Math.Sqrt(linear * linear + 4 * quadratic * f) - linear) / (2 * quadratic), force);
    }

    private const int SeedCourses = 12;
    private static readonly double[] Strengths = [1.0, 0.5];

    /// <summary>
    /// The way that sailors know for such a hull: it turns all the time, so it pushes while it points along the course, pulls back while it points against it, and
    /// only keeps turning in between. The search begins with these, since chance alone rarely finds a rhythm.
    /// </summary>
    private void Pulse(double[] thrust, double course, double strength, in PlanarState start, double[] shares, in PlanarDisturbance d)
    {
        var s = start;
        int n = _thrusters.Length;
        Array.Copy(_given, _now, n);
        for (int k = 0; k < Segments; k++)
        {
            for (int j = 0; j < n; j++)
            {
                var t = _thrusters[j];
                double ahead = Math.Cos(s.Yaw + s.Rate * SegmentS / 2 + Math.Atan2(t.DirY, t.DirX) - course);
                double order = shares[j] <= 0.02 ? 0 : ahead > 0.25 ? strength * t.MaxN : ahead < -0.25 ? strength * t.MinN : 0.25 * t.MaxN;
                thrust[k * n + j] = order;
            }
            s = Segment(s, thrust.AsSpan(k * n, n), shares, d);
        }
    }

    /// <param name="shares">Share of the ordered thrust that each thruster gives.</param>
    public DegradedPlan Plan(double nowS, in PlanarState state, double goalX, double goalY, ReadOnlySpan<PlanarThreat> threats, double[] shares, in PlanarDisturbance disturbance)
    {
        ArgumentNullException.ThrowIfNull(shares);
        if (shares.Length != _thrusters.Length) throw new ArgumentException("One share for each thruster", nameof(shares));
        int n = _thrusters.Length, moved = nowS - _at is >= 0 and < HorizonS ? (int)Math.Round((nowS - _at) / SegmentS) : -1;
        if (moved < 0) Array.Clear(_mean);
        else if (moved > 0)
        {
            Array.Copy(_mean, moved * n, _mean, 0, _mean.Length - moved * n);
            Array.Clear(_mean, _mean.Length - moved * n, moved * n);
        }
        if (moved != 0) _at = nowS;
        for (int i = 0; i < _spread.Length; i++) _spread[i] = shares[i % n] <= 0.02 ? 0 : 0.35 * (_thrusters[i % n].MaxN - _thrusters[i % n].MinN);
        var costs = new double[Samples];
        var order = new int[Samples];
        double best = Cost(_mean, state, goalX, goalY, threats, shares, disturbance, out _, out _, out _);
        Array.Copy(_mean, _trial, _mean.Length);
        bool seeded = false;
        for (int k = 0; k < SeedCourses; k++)
            foreach (double strength in Strengths)
            {
                Pulse(_samples[0], 2 * Math.PI * k / SeedCourses, strength, state, shares, disturbance);
                double cost = Cost(_samples[0], state, goalX, goalY, threats, shares, disturbance, out _, out _, out _);
                if (cost < best) { (best, seeded) = (cost, true); Array.Copy(_samples[0], _trial, _trial.Length); }
            }
        // A clearly better way to begin with leads the search from there on.
        if (seeded) Array.Copy(_trial, _mean, _mean.Length);
        for (int round = 0; round < Rounds; round++)
        {
            for (int p = 0; p < Samples; p++)
            {
                var u = _samples[p];
                for (int i = 0; i < u.Length; i++)
                {
                    var t = _thrusters[i % n];
                    double gauss = Math.Sqrt(-2 * Math.Log(1 - _random.NextDouble())) * Math.Cos(2 * Math.PI * _random.NextDouble());
                    u[i] = Math.Clamp(_mean[i] + _spread[i] * gauss, t.MinN, t.MaxN);
                }
                (costs[p], order[p]) = (Cost(u, state, goalX, goalY, threats, shares, disturbance, out _, out _, out _), p);
                if (costs[p] < best) { best = costs[p]; Array.Copy(u, _trial, u.Length); }
            }
            Array.Sort(costs, order);
            for (int i = 0; i < _mean.Length; i++)
            {
                double mean = 0, square = 0;
                for (int e = 0; e < Elite; e++) mean += _samples[order[e]][i];
                mean /= Elite;
                for (int e = 0; e < Elite; e++) square += (_samples[order[e]][i] - mean) * (_samples[order[e]][i] - mean);
                (_mean[i], _spread[i]) = (0.3 * _mean[i] + 0.7 * mean, 0.3 * _spread[i] + 0.7 * Math.Sqrt(square / Elite));
            }
        }
        // The best sequence that was really tried leads, not the mean of several, which may be no way at all.
        Array.Copy(_trial, _mean, _mean.Length);
        Cost(_mean, state, goalX, goalY, threats, shares, disturbance, out double clearance, out double off, out var end);
        double fx = 0, fy = 0, m = 0;
        for (int j = 0; j < n; j++)
        {
            double given = shares[j] * _mean[j];
            fx += given * _thrusters[j].DirX;
            fy += given * _thrusters[j].DirY;
            m += given * _thrusters[j].ArmM;
        }
        return new(fx, fy, m, double.IsFinite(clearance) ? clearance : null, off, end);
    }
}
