namespace Hydronom.Runtime.Sensors.Backends.Sim;

/// <summary>
/// C# GPS sensÃ¶rÃ¼ iÃ§in ayar modeli.
/// 
/// Bu model sim GPS ve ileride gelecek NMEA/UBX/GPSD backend'leri iÃ§in temel ayarlarÄ± taÅŸÄ±r.
/// </summary>
public sealed class SimGpsSensorOptions
{
    public string Source { get; set; } = "gps0";

    public string FrameId { get; set; } = "map";

    public string CalibrationId { get; set; } = "sim_gps_default";

    public double RateHz { get; set; } = 5.0;

    /// <summary>
    /// Sim GPS baÅŸlangÄ±Ã§ enlemi.
    /// Ä°stanbul'a yakÄ±n Ã¶rnek baÅŸlangÄ±Ã§ deÄŸeri.
    /// </summary>
    public double OriginLat { get; set; } = 41.0;

    /// <summary>
    /// Sim GPS baÅŸlangÄ±Ã§ boylamÄ±.
    /// </summary>
    public double OriginLon { get; set; } = 29.0;

    /// <summary>
    /// Sim araÃ§ x yÃ¶nÃ¼ hÄ±zÄ±, m/s.
    /// </summary>
    public double SimVxMetersPerSec { get; set; } = 0.4;

    /// <summary>
    /// Sim araÃ§ y yÃ¶nÃ¼ hÄ±zÄ±, m/s.
    /// </summary>
    public double SimVyMetersPerSec { get; set; } = 0.1;

    /// <summary>
    /// GPS HDOP deÄŸeri.
    /// KÃ¼Ã§Ã¼k deÄŸer daha iyi GPS kalitesini temsil eder.
    /// </summary>
    public double SimHdop { get; set; } = 0.9;

    /// <summary>
    /// Konum gÃ¼rÃ¼ltÃ¼sÃ¼, metre cinsinden.
    /// </summary>
    public double PositionNoiseMeters { get; set; } = 0.03;

    public int? RandomSeed { get; set; }

    /// <summary>Greatest depth of the antenna with a fix. Null for a vehicle that never dives. Radio does not pass through sea water.</summary>
    public double? MaxAntennaDepthMeters { get; set; }

    /// <summary>Signal conditions of the shared world. Null without one.</summary>
    public SimSurroundings? Surroundings { get; set; }

    public static SimGpsSensorOptions Default()
    {
        return new SimGpsSensorOptions();
    }

    public SimGpsSensorOptions CloneValidated()
    {
        if (string.IsNullOrWhiteSpace(Source))
            throw new ArgumentException("Sim GPS Source is required.", nameof(Source));
        if (string.IsNullOrWhiteSpace(FrameId))
            throw new ArgumentException("Sim GPS FrameId is required.", nameof(FrameId));
        if (string.IsNullOrWhiteSpace(CalibrationId))
            throw new ArgumentException("Sim GPS CalibrationId is required.", nameof(CalibrationId));
        if (!double.IsFinite(RateHz) || RateHz <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(RateHz), "Sim GPS RateHz must be finite and positive.");
        if (!double.IsFinite(OriginLat) || OriginLat < -90.0 || OriginLat > 90.0)
            throw new ArgumentOutOfRangeException(nameof(OriginLat), "OriginLat must be within [-90, 90].");
        if (!double.IsFinite(OriginLon) || OriginLon < -180.0 || OriginLon > 180.0)
            throw new ArgumentOutOfRangeException(nameof(OriginLon), "OriginLon must be within [-180, 180].");
        if (!double.IsFinite(SimVxMetersPerSec) || !double.IsFinite(SimVyMetersPerSec))
            throw new ArgumentOutOfRangeException(nameof(SimVxMetersPerSec), "Procedural GPS velocity must be finite.");
        if (!double.IsFinite(SimHdop) || SimHdop <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(SimHdop), "SimHdop must be finite and positive.");
        if (!double.IsFinite(PositionNoiseMeters) || PositionNoiseMeters < 0.0)
            throw new ArgumentOutOfRangeException(nameof(PositionNoiseMeters), "PositionNoiseMeters must be finite and non-negative.");

        return new SimGpsSensorOptions
        {
            Source = Source.Trim(),
            FrameId = FrameId.Trim(),
            CalibrationId = CalibrationId.Trim(),
            RateHz = RateHz,
            OriginLat = OriginLat,
            OriginLon = OriginLon,
            SimVxMetersPerSec = SimVxMetersPerSec,
            SimVyMetersPerSec = SimVyMetersPerSec,
            SimHdop = SimHdop,
            PositionNoiseMeters = PositionNoiseMeters,
            RandomSeed = RandomSeed,
            MaxAntennaDepthMeters = MaxAntennaDepthMeters,
            Surroundings = Surroundings
        };
    }
}
