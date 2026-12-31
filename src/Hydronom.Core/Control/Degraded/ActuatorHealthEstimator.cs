namespace Hydronom.Core.Control.Degraded;

/// <param name="Share">Share of its order that the drive gives, 0..1.</param>
/// <param name="ShareStd">Standard deviation of that estimate.</param>
/// <param name="StuckN">Thrust that it gives whatever it is told. 0 unless the motion shows one.</param>
public readonly record struct DriveEstimate(double Share, double ShareStd, double StuckN);

/// <summary>
/// Finds out from the motion what each drive still gives. It compares the thrust that was ordered with the acceleration and the turn that the vehicle measures,
/// by the equations of its hull. Wind and current look like a force that is fixed to the earth and are estimated beside the drives; a drive pushes with the hull.
/// It gets the own estimate of the vehicle and its own orders, nothing else.
/// </summary>
public sealed class ActuatorHealthEstimator
{
    public const double ChunkS = 0.5;
    /// <summary>Below this share a drive counts as reduced. Smaller losses are within what the drag of a profile leaves open.</summary>
    public const double ReducedShare = 0.8, StuckN = 4.0;
    private const double MotionNoiseMps = 0.03, TurnNoiseRadS = 0.008;
    private const double SurgeNoiseN = 4, SwayNoiseN = 5, MomentNoiseNm = 0.5;
    private readonly PlanarHull _hull;
    private readonly LevelThruster[] _thrusters;
    private readonly int _n, _size;
    private readonly double[] _x;
    private readonly double[,] _p;
    private readonly double[] _sum;
    private readonly bool[] _failed, _reduced, _stuck;
    private readonly int[] _agree;
    private double _elapsed, _moment, _u0, _v0, _r0, _yaw0, _surgeDrag, _swayDrag, _turnDrag;
    private bool _begun, _speedKnown;
    private double _uLast, _vLast;
    private readonly double _fastestMps2, _surgeNoise, _swayNoise, _momentNoise;
    private readonly double[] _offLimit;
    private int _odd;
    private double _recentSurprise;

    public ActuatorHealthEstimator(PlanarHull hull, IReadOnlyList<LevelThruster> thrusters)
    {
        ArgumentNullException.ThrowIfNull(hull);
        ArgumentNullException.ThrowIfNull(thrusters);
        (_hull, _thrusters, _n, _size) = (hull, [.. thrusters], thrusters.Count, 2 * thrusters.Count + 3);
        // No drive and no gust that the noise allows for speeds the hull up more than this. What jumps faster is not a speed but a sensor that came or went.
        _fastestMps2 = 3 * (_thrusters.Sum(t => Math.Max(t.MaxN, -t.MinN)) + 40) / Math.Max(0.1, hull.MassKg);
        // The motion is measured to a few centimeters per second and half a degree per second. On a heavy hull that is more force and moment than on a light one.
        double push = MotionNoiseMps * Math.Sqrt(2) / ChunkS * hull.MassKg, turn = TurnNoiseRadS * Math.Sqrt(2) / ChunkS * hull.InertiaKgM2;
        (_surgeNoise, _swayNoise, _momentNoise) = (Math.Max(SurgeNoiseN, push), Math.Max(SwayNoiseN, push), Math.Max(MomentNoiseNm, turn));
        _offLimit = [.. _thrusters.Select(t => Math.Max(StuckN, 0.1 * Math.Max(t.MaxN, -t.MinN)))];
        (_x, _p, _sum) = (new double[_size], new double[_size, _size], new double[_n]);
        (_failed, _reduced, _stuck, _agree) = (new bool[_n], new bool[_n], new bool[_n], new int[_n]);
        for (int j = 0; j < _n; j++) Restore(j);
        for (int i = 2 * _n; i < _size; i++) _p[i, i] = i == _size - 1 ? 0.05 : 25;
    }

    /// <summary>
    /// How much the current may become another one while the vehicle goes on, in m/s for the square root of a second. Zero at sea. In a river the water is fast in the
    /// middle, slow behind an island and at the bank, and a hull that leaves the fast part is braked by nothing but the water: no drive is to blame for that.
    /// </summary>
    public double FlowChangeMps { get; init; }

    private double FlowNoise(double speed, double linear, double quadratic) => Math.Pow((linear + 2 * quadratic * Math.Abs(speed)) * FlowChangeMps, 2);

    public long Chunks { get; private set; }
    /// <summary>How far the last measurement was from what the estimate expected, squared, for the turn. About 1 is usual.</summary>
    public double LastSurprise { get; private set; }

    /// <summary>What wind and current push with, in the world frame, as seen from the motion.</summary>
    public (double X, double Y) WorldForceN => (_x[2 * _n], _x[2 * _n + 1]);

    public DriveEstimate Of(int j) => _failed[j] ? new(0, 0, 0) : new(_reduced[j] || _stuck[j] ? Math.Clamp(_x[j], 0, 1) : 1, Math.Sqrt(_p[j, j]), _stuck[j] ? _x[_n + j] : 0);
    public bool AllGood => !Enumerable.Range(0, _n).Any(j => _failed[j] || _reduced[j] || _stuck[j]);

    /// <summary>The drive reports by itself that it gives nothing, or that it works again.</summary>
    public void Report(int j, bool works)
    {
        if (_failed[j] == !works) return;
        _failed[j] = !works;
        Restore(j);
    }

    /// <summary>Doubts what is known about a reduced drive, so that new motion counts more. Used when a trial order is given to it.</summary>
    public void Doubt(int j) => _p[j, j] = Math.Max(_p[j, j], 0.09);

    private void Restore(int j)
    {
        for (int i = 0; i < _size; i++) _p[j, i] = _p[i, j] = _p[_n + j, i] = _p[i, _n + j] = 0;
        (_x[j], _x[_n + j]) = (1, 0);
        (_p[j, j], _p[_n + j, _n + j]) = (0.0025, 0.25);
        (_reduced[j], _stuck[j], _agree[j]) = (false, false, 0);
    }

    /// <summary>Nothing measures the motion now. What was collected since the last comparison is dropped.</summary>
    public void Pause() => _begun = false;

    /// <param name="thrusts">Thrust that was ordered from each drive in this step, N.</param>
    /// <param name="knowsSpeed">False when nothing measures the speed over ground. The turn is used alone then, for the whole piece of time in which it was so.</param>
    public void Observe(in PlanarState s, ReadOnlySpan<double> thrusts, bool knowsSpeed, double dt)
    {
        if (thrusts.Length != _n || !(dt > 0) || !double.IsFinite(s.X + s.Y + s.Yaw + s.Vx + s.Vy + s.Rate)) { _begun = false; return; }
        var (sin, cos) = Math.SinCos(s.Yaw);
        double u = cos * s.Vx + sin * s.Vy, v = -sin * s.Vx + cos * s.Vy;
        if (!_begun)
        {
            (_speedKnown, _uLast, _vLast) = (knowsSpeed, s.Vx, s.Vy);
            (_begun, _elapsed, _moment, _surgeDrag, _swayDrag, _turnDrag, _u0, _v0, _r0, _yaw0) = (true, 0, 0, 0, 0, 0, s.Vx, s.Vy, s.Rate, s.Yaw);
            Array.Clear(_sum);
            return;
        }
        _elapsed += dt;
        if (!knowsSpeed || Math.Abs(s.Vx - _uLast) + Math.Abs(s.Vy - _vLast) > _fastestMps2 * dt + 0.3) _speedKnown = false;
        (_uLast, _vLast) = (s.Vx, s.Vy);
        for (int j = 0; j < _n; j++) _sum[j] += dt * thrusts[j];
        _surgeDrag += dt * (_hull.SurgeLinear + _hull.SurgeQuadratic * Math.Abs(u)) * u;
        _swayDrag += dt * (_hull.SwayLinear + _hull.SwayQuadratic * Math.Abs(v)) * v;
        _turnDrag += dt * (_hull.YawLinear + _hull.YawQuadratic * Math.Abs(s.Rate)) * s.Rate;
        if (_elapsed < ChunkS - 1e-9) return;
        double mid = _yaw0 + Math.IEEERemainder(s.Yaw - _yaw0, 2 * Math.PI) / 2;
        (sin, cos) = Math.SinCos(mid);
        double ax = _hull.MassKg * (s.Vx - _u0) / _elapsed, ay = _hull.MassKg * (s.Vy - _v0) / _elapsed;
        double turn = _hull.InertiaKgM2 * (s.Rate - _r0) / _elapsed + _turnDrag / _elapsed;
        double surge = cos * ax + sin * ay + _surgeDrag / _elapsed, sway = -sin * ax + cos * ay + _swayDrag / _elapsed;
        for (int j = 0; j < _n; j++) _sum[j] /= _elapsed;

        Predict(_elapsed, Math.Max(FlowNoise(u, _hull.SurgeLinear, _hull.SurgeQuadratic), FlowNoise(v, _hull.SwayLinear, _hull.SwayQuadratic)));
        var h = new double[_size];
        for (int j = 0; j < _n; j++) (h[j], h[_n + j]) = _failed[j] ? (0, 0) : (_thrusters[j].ArmM * _sum[j], _thrusters[j].ArmM);
        h[_size - 1] = 1;
        double surprise = Correct(h, turn, _momentNoise * _momentNoise, true);
        _odd = surprise > 9 ? _odd + 1 : 0;
        LastSurprise = surprise;
        // A smaller loss never surprises much at once, but it goes on doing so.
        _recentSurprise = 0.75 * _recentSurprise + Math.Min(surprise, 12);
        if (_odd >= 2 || _recentSurprise > 16)
        {
            // Something has changed at once. What was learned slowly about the drives no longer holds.
            for (int j = 0; j < _n; j++)
                if (!_failed[j]) { _p[j, j] += 0.15; _p[_n + j, _n + j] += 40; }
            (_odd, _recentSurprise) = (0, 0);
            Correct(h, turn, _momentNoise * _momentNoise, false);
        }
        if (_speedKnown)
        {
            for (int j = 0; j < _n; j++) (h[j], h[_n + j]) = _failed[j] ? (0, 0) : (_thrusters[j].DirX * _sum[j], _thrusters[j].DirX);
            (h[2 * _n], h[2 * _n + 1], h[_size - 1]) = (cos, sin, 0);
            Correct(h, surge, _surgeNoise * _surgeNoise, false);
            for (int j = 0; j < _n; j++) (h[j], h[_n + j]) = _failed[j] ? (0, 0) : (_thrusters[j].DirY * _sum[j], _thrusters[j].DirY);
            (h[2 * _n], h[2 * _n + 1]) = (-sin, cos);
            Correct(h, sway, _swayNoise * _swayNoise, false);
        }
        Judge();
        Chunks++;
        _speedKnown = knowsSpeed;
        (_elapsed, _surgeDrag, _swayDrag, _turnDrag, _u0, _v0, _r0, _yaw0) = (0, 0, 0, 0, s.Vx, s.Vy, s.Rate, s.Yaw);
        Array.Clear(_sum);
    }

    private void Predict(double dt, double flow)
    {
        for (int j = 0; j < _n; j++)
        {
            if (_failed[j]) continue;
            _p[j, j] = Math.Min(0.25, _p[j, j] + (_reduced[j] ? 3e-4 : 2e-4) * dt);
            // What failed may work again, so a reduced drive is followed more closely than a good one.
            // A drive that is not stuck has no thrust of its own: the estimate falls back to that.
            double back = _stuck[j] ? 1 : Math.Exp(-dt / 20);
            _x[_n + j] *= back;
            for (int i = 0; i < _size; i++) { _p[_n + j, i] *= back; _p[i, _n + j] *= back; }
            _p[_n + j, _n + j] = Math.Min(100, _p[_n + j, _n + j] + 0.002 * dt);
        }
        for (int i = 2 * _n; i < _size - 1; i++) _p[i, i] = Math.Min(50 + 20 * flow, _p[i, i] + (0.4 + flow) * dt);
        _p[_size - 1, _size - 1] = Math.Min(0.05, _p[_size - 1, _size - 1] + 0.001 * dt);
    }

    private double Correct(double[] h, double measured, double noise, bool cautious)
    {
        var ph = new double[_size];
        double expected = 0, spread = noise;
        for (int i = 0; i < _size; i++)
        {
            for (int k = 0; k < _size; k++) ph[i] += _p[i, k] * h[k];
            expected += h[i] * _x[i];
        }
        for (int i = 0; i < _size; i++) spread += h[i] * ph[i];
        double off = measured - expected, surprise = off * off / spread;
        // One odd value may be a wave. It moves the estimate little until the next one says the same.
        if (cautious && surprise > 9) spread *= surprise / 4;
        for (int i = 0; i < _size; i++) _x[i] += ph[i] / spread * off;
        for (int i = 0; i < _size; i++) for (int k = 0; k < _size; k++) _p[i, k] -= ph[i] * ph[k] / spread;
        for (int j = 0; j < _n; j++) _x[j] = Math.Clamp(_x[j], -0.1, 1.1);
        return surprise;
    }

    /// <summary>A drive changes its state only after two seconds that say the same, and comes back only when it is clearly good again.</summary>
    private void Judge()
    {
        for (int j = 0; j < _n; j++)
        {
            if (_failed[j]) continue;
            double std = Math.Sqrt(_p[j, j]), offStd = Math.Sqrt(_p[_n + j, _n + j]);
            bool reduced = _reduced[j] ? !(_x[j] > 0.9 && std < 0.12) : _x[j] + 1.5 * std < 0.9 && _x[j] < ReducedShare;
            bool stuck = Math.Abs(_x[_n + j]) > (_stuck[j] ? 0.5 : 1) * _offLimit[j] && (_stuck[j] || Math.Abs(_x[_n + j]) > 2.5 * offStd);
            if (reduced == _reduced[j] && stuck == _stuck[j]) { _agree[j] = 0; continue; }
            if (++_agree[j] < 4) continue;
            (_reduced[j], _stuck[j], _agree[j]) = (reduced, stuck, 0);
        }
    }
}
