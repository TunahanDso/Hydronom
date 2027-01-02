using Hydronom.Core.Domain;

namespace Hydronom.Core.Fleet.Operation;

/// <summary>
/// How much looks that show nothing say about a place. A vehicle does not know exactly where it is, and nobody knows exactly where the object lies, so an object
/// could be anywhere around the named place. A look only speaks against the spots that were in good view. What nobody looked at stays possible, however often the
/// middle was looked at: not to have seen something is not the same as nothing being there.
/// </summary>
public sealed class AbsenceEvidence
{
    /// <summary>A look that shows nothing halves the belief in a spot at best. All frames of a look share the same light, angle and calibration.</summary>
    public const double LookTrust = 0.5;
    private const double SpacingM = 2, ReachSigma = 3;
    private const int FramesPerLook = 3;
    private readonly Vec3 _place;
    private readonly double _halfM;
    private readonly int _side;
    private readonly double[] _missed;
    private readonly int[] _frames;

    /// <param name="stdM">Largest spread of the error to expect: that of the place and that of the observer's own position together, per axis.</param>
    /// <param name="mostM">Half the width of the largest place that is worth a grid of its own.</param>
    public AbsenceEvidence(Vec3 place, double stdM, double mostM = 40)
    {
        _place = place;
        _halfM = Math.Clamp(ReachSigma * Math.Max(1.5, stdM) + 4, 10, mostM);
        _side = 2 * (int)Math.Ceiling(_halfM / SpacingM) + 1;
        _missed = new double[_side * _side];
        _frames = new int[_side * _side];
        Array.Fill(_missed, 1);
    }

    /// <summary>How far from the named place a return may lie and still be the object that is looked for.</summary>
    public static double ReachM(double stdM) => Math.Max(10, ReachSigma * stdM + 4);

    private Vec3 Spot(int i) => _place + new Vec3((i % _side - _side / 2) * SpacingM, (i / _side - _side / 2) * SpacingM, 0);

    /// <summary>One frame of the sensor. <paramref name="inView"/> tells whether an object at a spot would have been in good view.</summary>
    public void Frame(Func<Vec3, bool> inView)
    {
        for (int i = 0; i < _frames.Length; i++)
            if (inView(Spot(i))) _frames[i]++;
    }

    /// <summary>End of a look. Empty: it returned nothing from anywhere near the place.</summary>
    public void EndLook(bool empty, double trust = LookTrust)
    {
        for (int i = 0; i < _frames.Length; i++)
        {
            if (empty && _frames[i] >= FramesPerLook) _missed[i] *= 1 - Math.Clamp(trust, 0, LookTrust);
            _frames[i] = 0;
        }
    }

    /// <summary>Nobody can look at a spot from here. It is no longer worth the way, but it does not count as seen.</summary>
    public void Give(Vec3 spot, double radiusM)
    {
        for (int i = 0; i < _frames.Length; i++) if (Spot(i) - spot is var d && d.X * d.X + d.Y * d.Y <= radiusM * radiusM) (_given ??= new bool[_frames.Length])[i] = true;
    }

    private bool[]? _given;

    /// <summary>Natural logarithm of how much less likely the object has become. Zero before any look; it ends at the share of the spots that nobody saw.</summary>
    public double LogRatio(double stdM) => Math.Log(Math.Max(1e-9, Left(stdM, out _)));

    /// <summary>The spot whose view would help most, or null when nothing worth a look is left.</summary>
    public Vec3? NextSpot(double stdM, double viewRadiusM = 6, double worthwhile = 0.01)
    {
        double left = Left(stdM, out var weight);
        (double Gain, int I) best = (worthwhile * Math.Max(left, 0.05), -1);
        int r = (int)(viewRadiusM / SpacingM);
        for (int i = 0; i < _missed.Length; i++)
        {
            int cx = i % _side, cy = i / _side;
            double gain = 0;
            for (int y = Math.Max(0, cy - r); y <= Math.Min(_side - 1, cy + r); y++)
                for (int x = Math.Max(0, cx - r); x <= Math.Min(_side - 1, cx + r); x++)
                    if ((x - cx) * (x - cx) + (y - cy) * (y - cy) <= r * r && _given?[y * _side + x] != true) gain += weight[y * _side + x] * _missed[y * _side + x];
            if (gain > best.Gain * 1.0001) best = (gain, i);
        }
        return best.I < 0 ? null : Spot(best.I);
    }

    private double Left(double stdM, out double[] weight)
    {
        double s = Math.Max(1, stdM), sum = 0, left = 0;
        weight = new double[_missed.Length];
        for (int i = 0; i < weight.Length; i++)
        {
            var d = Spot(i) - _place;
            sum += weight[i] = Math.Exp(-(d.X * d.X + d.Y * d.Y) / (2 * s * s));
        }
        // What lies beyond the grid was never looked at.
        double all = Math.Max(sum, 2 * Math.PI * s * s / (SpacingM * SpacingM));
        for (int i = 0; i < weight.Length; i++) left += (weight[i] /= all) * _missed[i];
        return Math.Min(1, left + Math.Max(0, 1 - sum / all));
    }
}
