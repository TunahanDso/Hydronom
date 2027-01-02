namespace Hydronom.Core.Control;

/// <summary>
/// Height that an aircraft keeps while a guard steers it away from something. Each order of a guard names the height of that moment. Whatever the aircraft sank meanwhile thereby became
/// the new height, and in twenty seconds it went from four metres into the water. So the height of the first order stays, and since nothing stands above it, it also climbs: that is the one way
/// out that is always free.
/// </summary>
public sealed class GuardHeight
{
    public const double ClimbM = 4.0, ForgetS = 5.0;
    private double? _beganZ;
    private double _lastS;

    /// <summary>Height to order now. Short gaps between two orders belong to the same way out.</summary>
    public double Keep(double nowS, double z, bool climbs)
    {
        if (_beganZ is null || nowS - _lastS > ForgetS || nowS < _lastS) _beganZ = z;
        _lastS = nowS;
        return _beganZ.Value + (climbs ? ClimbM : 0.0);
    }
}
