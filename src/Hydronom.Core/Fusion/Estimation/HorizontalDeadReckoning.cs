using Hydronom.Core.Domain;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Dvl.Models;

namespace Hydronom.Core.Fusion.Estimation;

/// <summary>A position that came from outside the vehicle, for example over an acoustic link. It is valid for its capture time, not for its arrival.</summary>
public readonly record struct ExternalPositionFix(DateTime CaptureUtc, double X, double Y, double StdM, string SourceId);

/// <summary>What became of an external fix.</summary>
public readonly record struct PositionFixResult(bool Accepted, double InnovationM, double StdBeforeM, double StdAfterM, string Reason);

/// <summary>
/// Horizontal position of a vehicle that has bottom-track velocity and a heading but no GNSS. It integrates the measured velocity from the last
/// known position. The uncertainty grows with the distance and never shrinks without a measurement of the position.
/// A vehicle without a DVL never creates this object, so nothing changes for it.
/// </summary>
public sealed class HorizontalDeadReckoning
{
    /// <summary>A velocity older than this is not carried on.</summary>
    public const double MaxVelocityAgeSeconds = 1.0;
    // Scale error of the log and heading error of the compass, as a part of the distance covered.
    private const double DriftPerMeter = 0.015;
    private const double GnssStdM = 0.5;
    private const double GateSigma = 4.0;
    /// <summary>The part of the error of an external fix that the next fixes have too: the compass and the mounting of whoever measured. Many fixes do not average it out.</summary>
    private const double CommonShare = 0.5;
    private const double HistorySeconds = 60.0;

    private readonly Queue<(DateTime At, double X, double Y)> _history = new();
    private DateTime _at, _velocityAt;
    private double _x, _y, _variance, _drift;
    private Vec3 _body;

    public bool HasPosition { get; private set; }
    public double X => _x;
    public double Y => _y;
    public double StdM => HasPosition ? Math.Sqrt(_variance) + _drift : double.PositiveInfinity;
    public double WorldVx { get; private set; }
    public double WorldVy { get; private set; }

    public bool HasVelocityAt(DateTime now) => _velocityAt != default && now >= _velocityAt && (now - _velocityAt).TotalSeconds <= MaxVelocityAgeSeconds;

    public void SetVelocity(SensorSample sample, DvlSampleData dvl)
    {
        if (!dvl.BottomLock || !dvl.IsFinite || sample.TimestampUtc <= _velocityAt) return;
        (_velocityAt, _body) = (sample.TimestampUtc, new(dvl.ForwardMps, dvl.LeftMps, dvl.UpMps));
    }

    /// <summary>Moves the position on to <paramref name="now"/>. False when there is no start or no usable velocity.</summary>
    public bool Advance(DateTime now, double yawDeg, double rollDeg = 0, double pitchDeg = 0)
    {
        if (HasVelocityAt(now))
        {
            // The log is fixed to the hull. A tilted hull that sinks has a part of its vertical speed on the other axes.
            var world = new Orientation(rollDeg, pitchDeg, yawDeg).BodyToWorld(_body);
            (WorldVx, WorldVy) = (world.X, world.Y);
        }
        if (!HasPosition || !HasVelocityAt(now)) return false;
        double dt = (now - _at).TotalSeconds;
        if (dt < 0) return false;
        // A gap that no velocity covers cannot be bridged: the position is lost until the next fix.
        if (dt > MaxVelocityAgeSeconds) { HasPosition = false; return false; }
        (_x, _y, _at) = (_x + WorldVx * dt, _y + WorldVy * dt, now);
        _drift += DriftPerMeter * Math.Sqrt(WorldVx * WorldVx + WorldVy * WorldVy) * dt;
        Remember();
        return true;
    }

    /// <summary>GNSS at the surface. The first one starts the navigation; later ones correct it.</summary>
    public void CorrectWithGnss(DateTime at, double x, double y, double? hdop)
    {
        double std = GnssStdM * Math.Max(0.5, hdop ?? 1.0);
        if (!HasPosition || StdM > 1e6) { (_x, _y, _variance, _drift) = (x, y, std * std, 0); HasPosition = true; }
        else
        {
            Correct(x - _x, y - _y, std);
            // The slow wander of the receiver is in every one of its positions. A thousand of them know no more than that.
            _variance = Math.Max(_variance, CommonShare * CommonShare * std * std);
        }
        _at = at;
        Remember();
    }

    /// <summary>Corrects with a fix of an earlier time: the error it shows at its capture time is taken as the error of now.</summary>
    public PositionFixResult Correct(ExternalPositionFix fix)
    {
        double before = StdM;
        PositionFixResult Refuse(string reason, double innovation = 0) => new(false, innovation, before, before, reason);
        if (!HasPosition) return Refuse("NO_POSITION_TO_CORRECT");
        if (!double.IsFinite(fix.X) || !double.IsFinite(fix.Y) || !double.IsFinite(fix.StdM) || fix.StdM <= 0) return Refuse("INVALID_FIX");
        var then = _history.Where(h => h.At <= fix.CaptureUtc).Select(h => ((DateTime At, double X, double Y)?)h).LastOrDefault();
        if (then is not { } past || (fix.CaptureUtc - past.At).TotalSeconds > 1) return Refuse("FIX_TOO_OLD");
        double dx = fix.X - past.X, dy = fix.Y - past.Y, innovation = Math.Sqrt(dx * dx + dy * dy);
        if (innovation > GateSigma * Math.Sqrt(before * before + fix.StdM * fix.StdM) + 1) return Refuse("FIX_OUTSIDE_GATE", innovation);
        var (oldX, oldY) = (_x, _y);
        Correct(dx, dy, fix.StdM);
        double common = Math.Min(before, CommonShare * fix.StdM);
        _variance = Math.Max(_variance, common * common);
        // Earlier positions share the corrected error. Otherwise the next late fix would count it twice.
        var moved = _history.Select(h => (h.At, h.X + _x - oldX, h.Y + _y - oldY)).ToArray();
        _history.Clear();
        foreach (var h in moved) _history.Enqueue(h);
        return new(true, innovation, before, StdM, "FIX_APPLIED");
    }

    private void Correct(double dx, double dy, double std)
    {
        double variance = StdM * StdM, gain = variance / (variance + std * std);
        (_x, _y) = (_x + gain * dx, _y + gain * dy);
        (_variance, _drift) = ((1 - gain) * variance, 0);
    }

    private void Remember()
    {
        _history.Enqueue((_at, _x, _y));
        while (_history.Count > 1 && (_at - _history.Peek().At).TotalSeconds > HistorySeconds) _history.Dequeue();
    }
}
