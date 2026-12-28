namespace Hydronom.Runtime.Sensors.Backends.Sim;

/// <summary>
/// C# simülasyon depth sensörü için ayar modeli.
///
/// Hydronom world convention:
/// - Z yukarı yöndür.
/// - Depth pozitif aşağı yöndür.
/// - Bu yüzden depth = max(0, -Z) olarak hesaplanır.
/// </summary>
public sealed class SimDepthSensorOptions
{
    public string Source { get; set; } = "depth0";

    public string FrameId { get; set; } = "depth_link";

    public string CalibrationId { get; set; } = "sim_depth_default";

    public double RateHz { get; set; } = 20.0;

    /// <summary>
    /// Basit simülasyon depth gürültüsü.
    /// Metre cinsindendir.
    /// </summary>
    public double DepthNoiseMeters { get; set; } = 0.01;

    /// <summary>
    /// Atmosfer / yüzey basıncı.
    /// kPa cinsindendir.
    /// </summary>
    public double SurfacePressureKPa { get; set; } = 101.3;

    /// <summary>
    /// Yaklaşık su basınç artışı.
    /// 1 metre su derinliği yaklaşık 9.81 kPa kabul edilir.
    /// </summary>
    public double PressureKPaPerMeter { get; set; } = 9.81;

    public double SimTemperatureC { get; set; } = 22.0;

    /// <summary>
    /// Truth provider yoksa üretilecek procedural derinlik.
    /// </summary>
    public double ProceduralDepthMeters { get; set; } = 1.0;

    /// <summary>
    /// When true, acts as a barometric altimeter for aerial vehicles (reports AltitudeMeters = +Z and barometric pressure).
    /// When false (default), acts as an underwater pressure depth sensor (reports DepthMeters = max(0, -Z)).
    /// </summary>
    public bool MeasureAltitude { get; set; } = false;

    public int? RandomSeed { get; set; }

    public static SimDepthSensorOptions Default()
    {
        return new SimDepthSensorOptions();
    }

    public SimDepthSensorOptions CloneValidated()
    {
        if (string.IsNullOrWhiteSpace(Source))
            throw new ArgumentException("Sim Depth Source is required.", nameof(Source));
        if (string.IsNullOrWhiteSpace(FrameId))
            throw new ArgumentException("Sim Depth FrameId is required.", nameof(FrameId));
        if (string.IsNullOrWhiteSpace(CalibrationId))
            throw new ArgumentException("Sim Depth CalibrationId is required.", nameof(CalibrationId));
        if (!double.IsFinite(RateHz) || RateHz <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(RateHz), "Sim Depth RateHz must be finite and positive.");
        if (!double.IsFinite(DepthNoiseMeters) || DepthNoiseMeters < 0.0)
            throw new ArgumentOutOfRangeException(nameof(DepthNoiseMeters), "DepthNoiseMeters must be finite and non-negative.");
        if (!double.IsFinite(SurfacePressureKPa) || SurfacePressureKPa <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(SurfacePressureKPa), "SurfacePressureKPa must be finite and positive.");
        if (!double.IsFinite(PressureKPaPerMeter) || PressureKPaPerMeter <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(PressureKPaPerMeter), "PressureKPaPerMeter must be finite and positive.");
        if (!double.IsFinite(SimTemperatureC))
            throw new ArgumentOutOfRangeException(nameof(SimTemperatureC), "SimTemperatureC must be finite.");
        if (!double.IsFinite(ProceduralDepthMeters) || ProceduralDepthMeters < 0.0)
            throw new ArgumentOutOfRangeException(nameof(ProceduralDepthMeters), "ProceduralDepthMeters must be finite and non-negative.");

        return new SimDepthSensorOptions
        {
            Source = Source.Trim(),
            FrameId = FrameId.Trim(),
            CalibrationId = CalibrationId.Trim(),
            RateHz = RateHz,
            DepthNoiseMeters = DepthNoiseMeters,
            SurfacePressureKPa = SurfacePressureKPa,
            PressureKPaPerMeter = PressureKPaPerMeter,
            SimTemperatureC = SimTemperatureC,
            ProceduralDepthMeters = ProceduralDepthMeters,
            MeasureAltitude = MeasureAltitude,
            RandomSeed = RandomSeed
        };
    }

    public SimDepthSensorOptions Sanitized()
    {
        return new SimDepthSensorOptions
        {
            Source = string.IsNullOrWhiteSpace(Source) ? "depth0" : Source.Trim(),
            FrameId = string.IsNullOrWhiteSpace(FrameId) ? "depth_link" : FrameId.Trim(),
            CalibrationId = string.IsNullOrWhiteSpace(CalibrationId) ? "sim_depth_default" : CalibrationId.Trim(),
            RateHz = SafePositive(RateHz, 20.0),
            DepthNoiseMeters = SafeNonNegative(DepthNoiseMeters),
            SurfacePressureKPa = SafePositive(SurfacePressureKPa, 101.3),
            PressureKPaPerMeter = SafePositive(PressureKPaPerMeter, 9.81),
            SimTemperatureC = double.IsFinite(SimTemperatureC) ? SimTemperatureC : 22.0,
            ProceduralDepthMeters = SafeNonNegative(ProceduralDepthMeters),
            MeasureAltitude = MeasureAltitude,
            RandomSeed = RandomSeed
        };
    }

    private static double SafePositive(double value, double fallback)
    {
        return double.IsFinite(value) && value > 0.0 ? value : fallback;
    }

    private static double SafeNonNegative(double value)
    {
        return double.IsFinite(value) && value >= 0.0 ? value : 0.0;
    }
}