namespace Hydronom.Runtime.Sensors.Backends.Sim;

/// <summary>
/// C# IMU sensÃ¶rÃ¼ iÃ§in ayar modeli.
/// 
/// Bu model hem sim IMU hem de ileride gelecek gerÃ§ek serial/I2C/SPI IMU
/// backend'leri iÃ§in ortak temel ayarlarÄ± taÅŸÄ±r.
/// </summary>
public sealed class SimImuSensorOptions
{
    public string Source { get; set; } = "imu0";

    public string FrameId { get; set; } = "base_link";

    public string CalibrationId { get; set; } = "sim_imu_default";

    public double RateHz { get; set; } = 100.0;

    /// <summary>
    /// SimÃ¼lasyon yaw hÄ±zÄ±.
    /// Derece/saniye cinsindendir.
    /// </summary>
    public double SimYawRateDegPerSec { get; set; } = 5.0;

    /// <summary>
    /// SimÃ¼lasyon roll salÄ±nÄ±m genliÄŸi.
    /// Derece cinsindendir.
    /// </summary>
    public double SimRollAmplitudeDeg { get; set; } = 2.0;

    /// <summary>
    /// SimÃ¼lasyon pitch salÄ±nÄ±m genliÄŸi.
    /// Derece cinsindendir.
    /// </summary>
    public double SimPitchAmplitudeDeg { get; set; } = 1.2;

    /// <summary>
    /// IMU sÄ±caklÄ±k simÃ¼lasyonu.
    /// </summary>
    public double SimTemperatureC { get; set; } = 32.0;

    /// <summary>
    /// Ã‡ok kÃ¼Ã§Ã¼k sahte noise Ã¼retmek iÃ§in kullanÄ±lÄ±r.
    /// Åimdilik basit tutuldu; gerÃ§ek noise model ileride ayrÄ± profile taÅŸÄ±nacak.
    /// </summary>
    public double NoiseScale { get; set; } = 0.002;

    public int? RandomSeed { get; set; }
    /// <summary>Errors of the heading come from here. Null gives the true heading.</summary>
    public SimSurroundings? Surroundings { get; set; }

    public static SimImuSensorOptions Default()
    {
        return new SimImuSensorOptions();
    }

    public SimImuSensorOptions CloneValidated()
    {
        if (string.IsNullOrWhiteSpace(Source))
            throw new ArgumentException("Sim IMU Source is required.", nameof(Source));
        if (string.IsNullOrWhiteSpace(FrameId))
            throw new ArgumentException("Sim IMU FrameId is required.", nameof(FrameId));
        if (string.IsNullOrWhiteSpace(CalibrationId))
            throw new ArgumentException("Sim IMU CalibrationId is required.", nameof(CalibrationId));
        if (!double.IsFinite(RateHz) || RateHz <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(RateHz), "Sim IMU RateHz must be finite and positive.");
        if (!double.IsFinite(SimYawRateDegPerSec))
            throw new ArgumentOutOfRangeException(nameof(SimYawRateDegPerSec), "SimYawRateDegPerSec must be finite.");
        if (!double.IsFinite(SimRollAmplitudeDeg))
            throw new ArgumentOutOfRangeException(nameof(SimRollAmplitudeDeg), "SimRollAmplitudeDeg must be finite.");
        if (!double.IsFinite(SimPitchAmplitudeDeg))
            throw new ArgumentOutOfRangeException(nameof(SimPitchAmplitudeDeg), "SimPitchAmplitudeDeg must be finite.");
        if (!double.IsFinite(SimTemperatureC))
            throw new ArgumentOutOfRangeException(nameof(SimTemperatureC), "SimTemperatureC must be finite.");
        if (!double.IsFinite(NoiseScale) || NoiseScale < 0.0)
            throw new ArgumentOutOfRangeException(nameof(NoiseScale), "NoiseScale must be finite and non-negative.");

        return new SimImuSensorOptions
        {
            Source = Source.Trim(),
            FrameId = FrameId.Trim(),
            CalibrationId = CalibrationId.Trim(),
            RateHz = RateHz,
            SimYawRateDegPerSec = SimYawRateDegPerSec,
            SimRollAmplitudeDeg = SimRollAmplitudeDeg,
            SimPitchAmplitudeDeg = SimPitchAmplitudeDeg,
            SimTemperatureC = SimTemperatureC,
            NoiseScale = NoiseScale,
            RandomSeed = RandomSeed,
            Surroundings = Surroundings
        };
    }
}
