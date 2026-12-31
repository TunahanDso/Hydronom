using System;
using Hydronom.Core.Domain;

namespace Hydronom.Core.Sensors.Hardware.Gnss;

/// <summary>
/// WGS-84 ellipsoidal geodetic &lt;-&gt; local ENU (East-North-Up) tangent-plane projector (SI meters/degrees).
/// Uses standard WGS-84 semi-major axis a = 6378137.0 m and flattening f = 1 / 298.257223563.
/// </summary>
public sealed class LocalEnuProjector
{
    public const double Wgs84SemiMajorAxisM = 6_378_137.0;
    public const double Wgs84Flattening = 1.0 / 298.257223563;
    public const double Wgs84EccentricitySq = Wgs84Flattening * (2.0 - Wgs84Flattening);

    private readonly double _refLatRad;
    private readonly double _refLonRad;
    private readonly double _sinLat;
    private readonly double _cosLat;
    private readonly double _sinLon;
    private readonly double _cosLon;
    private readonly Vec3 _refEcef;

    public double ReferenceLatitudeDeg { get; }
    public double ReferenceLongitudeDeg { get; }
    public double ReferenceAltitudeM { get; }

    public LocalEnuProjector(double referenceLatitudeDeg, double referenceLongitudeDeg, double referenceAltitudeM = 0.0)
    {
        if (!double.IsFinite(referenceLatitudeDeg) || referenceLatitudeDeg < -90.0 || referenceLatitudeDeg > 90.0)
            throw new ArgumentOutOfRangeException(nameof(referenceLatitudeDeg), "Latitude must be in [-90, 90] deg.");
        if (!double.IsFinite(referenceLongitudeDeg) || referenceLongitudeDeg < -180.0 || referenceLongitudeDeg > 180.0)
            throw new ArgumentOutOfRangeException(nameof(referenceLongitudeDeg), "Longitude must be in [-180, 180] deg.");
        if (!double.IsFinite(referenceAltitudeM))
            throw new ArgumentOutOfRangeException(nameof(referenceAltitudeM), "Altitude must be finite.");

        ReferenceLatitudeDeg = referenceLatitudeDeg;
        ReferenceLongitudeDeg = referenceLongitudeDeg;
        ReferenceAltitudeM = referenceAltitudeM;

        _refLatRad = referenceLatitudeDeg * Math.PI / 180.0;
        _refLonRad = referenceLongitudeDeg * Math.PI / 180.0;
        _sinLat = Math.Sin(_refLatRad);
        _cosLat = Math.Cos(_refLatRad);
        _sinLon = Math.Sin(_refLonRad);
        _cosLon = Math.Cos(_refLonRad);
        _refEcef = GeodeticToEcef(referenceLatitudeDeg, referenceLongitudeDeg, referenceAltitudeM);
    }

    public static Vec3 GeodeticToEcef(double latDeg, double lonDeg, double altM)
    {
        double lat = latDeg * Math.PI / 180.0;
        double lon = lonDeg * Math.PI / 180.0;
        double sinLat = Math.Sin(lat);
        double cosLat = Math.Cos(lat);
        double sinLon = Math.Sin(lon);
        double cosLon = Math.Cos(lon);

        double n = Wgs84SemiMajorAxisM / Math.Sqrt(1.0 - Wgs84EccentricitySq * sinLat * sinLat);
        double x = (n + altM) * cosLat * cosLon;
        double y = (n + altM) * cosLat * sinLon;
        double z = (n * (1.0 - Wgs84EccentricitySq) + altM) * sinLat;
        return new Vec3(x, y, z);
    }

    /// <summary>
    /// Converts WGS-84 geodetic coordinates to local ENU (X = East m, Y = North m, Z = Up m).
    /// </summary>
    public Vec3 GeodeticToEnu(double latDeg, double lonDeg, double altM)
    {
        var ecef = GeodeticToEcef(latDeg, lonDeg, altM);
        double dx = ecef.X - _refEcef.X;
        double dy = ecef.Y - _refEcef.Y;
        double dz = ecef.Z - _refEcef.Z;

        double east = -_sinLon * dx + _cosLon * dy;
        double north = -_sinLat * _cosLon * dx - _sinLat * _sinLon * dy + _cosLat * dz;
        double up = _cosLat * _cosLon * dx + _cosLat * _sinLon * dy + _sinLat * dz;
        return new Vec3(east, north, up);
    }

    /// <summary>
    /// Inverse projection from local ENU (m) back to WGS-84 (latDeg, lonDeg, altM) via Bowring/iterative ECEF.
    /// </summary>
    public (double LatitudeDeg, double LongitudeDeg, double AltitudeM) EnuToGeodetic(Vec3 enu)
    {
        double dx = -_sinLon * enu.X - _sinLat * _cosLon * enu.Y + _cosLat * _cosLon * enu.Z;
        double dy = _cosLon * enu.X - _sinLat * _sinLon * enu.Y + _cosLat * _sinLon * enu.Z;
        double dz = _cosLat * enu.Y + _sinLat * enu.Z;

        double x = _refEcef.X + dx;
        double y = _refEcef.Y + dy;
        double z = _refEcef.Z + dz;

        double lon = Math.Atan2(y, x);
        double p = Math.Sqrt(x * x + y * y);
        double lat = Math.Atan2(z, p * (1.0 - Wgs84EccentricitySq));

        for (int i = 0; i < 6; i++)
        {
            double sinLat = Math.Sin(lat);
            double n = Wgs84SemiMajorAxisM / Math.Sqrt(1.0 - Wgs84EccentricitySq * sinLat * sinLat);
            lat = Math.Atan2(z + Wgs84EccentricitySq * n * sinLat, p);
        }

        double sinFinal = Math.Sin(lat);
        double cosFinal = Math.Cos(lat);
        double nFinal = Wgs84SemiMajorAxisM / Math.Sqrt(1.0 - Wgs84EccentricitySq * sinFinal * sinFinal);
        double alt = Math.Abs(cosFinal) > 1e-10
            ? p / cosFinal - nFinal
            : Math.Abs(z) / Math.Abs(sinFinal) - nFinal * (1.0 - Wgs84EccentricitySq);

        return (lat * 180.0 / Math.PI, lon * 180.0 / Math.PI, alt);
    }
}
