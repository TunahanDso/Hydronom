using System;
using System.Collections.Generic;
using HydronomOps.Gateway.Contracts.Common;

namespace HydronomOps.Gateway.Contracts.Sensors;

/// <summary>
/// SensÃ¶r durum Ã¶zetini taÅŸÄ±r.
/// </summary>
public sealed class SensorStateDto
{
    /// <summary>
    /// Paket zamanÄ±.
    /// </summary>
    public DateTime TimestampUtc { get; set; }

    /// <summary>
    /// AraÃ§ kimliÄŸi.
    /// </summary>
    public string VehicleId { get; set; } = "hydronom-main";

    /// <summary>
    /// SensÃ¶r adÄ±.
    /// </summary>
    public string SensorName { get; set; } = string.Empty;

    /// <summary>
    /// SensÃ¶r tipi.
    /// Ã–rn: imu, gps, lidar, camera.
    /// </summary>
    public string SensorType { get; set; } = string.Empty;

    /// <summary>
    /// SensÃ¶r kaynaÄŸÄ± / backend bilgisi.
    /// </summary>
    public string? Source { get; set; }

    /// <summary>
    /// SensÃ¶r arka uÃ§ sÃ¼rÃ¼cÃ¼sÃ¼.
    /// </summary>
    public string? Backend { get; set; }

    /// <summary>
    /// Simülasyon modu mu.
    /// </summary>
    public bool IsSimulated { get; set; }

    /// <summary>
    /// Kayıt/replay kaynağı mı.
    /// </summary>
    public bool IsReplay { get; set; }

    /// <summary>
    /// Açık kaynak kökeni: Simulated, Replay, SimulatedReplay, Physical veya Unclassified.
    /// </summary>
    public string Provenance { get; set; } = "Unclassified";

    /// <summary>
    /// Sensör aktif mi.
    /// </summary>
    public bool IsEnabled { get; set; }

    /// <summary>
    /// Sensörden veri geliyor mu.
    /// </summary>
    public bool IsHealthy { get; set; }

    /// <summary>
    /// Konfigüre edilen yayın / örnekleme hızı.
    /// </summary>
    public double? ConfiguredRateHz { get; set; }

    /// <summary>
    /// Ölçülen efektif hız.
    /// </summary>
    public double? EffectiveRateHz { get; set; }

    /// <summary>
    /// Son veri zamanı (temporal evidence varsa en eski bileşen ölçüm zamanı).
    /// </summary>
    public DateTime? LastSampleUtc { get; set; }

    /// <summary>
    /// Son hata mesajı.
    /// </summary>
    public string? LastError { get; set; }

    /// <summary>
    /// Füzyon bileşen düzeyinde kayıpsız zamansal kanıt.
    /// </summary>
    public FusionTemporalEvidenceDto? TemporalEvidence { get; set; }

    /// <summary>
    /// Sensöre ait özet metrikler.
    /// </summary>
    public Dictionary<string, double> Metrics { get; set; } = new();

    /// <summary>
    /// Sensöre ait metinsel durum alanları.
    /// </summary>
    public Dictionary<string, string> Fields { get; set; } = new();

    /// <summary>
    /// Veri tazelik özeti.
    /// </summary>
    public FreshnessDto? Freshness { get; set; }
}

public sealed class FusionObservationDto
{
    public string SampleId { get; set; } = string.Empty;
    public string SensorId { get; set; } = string.Empty;
    public string SourceId { get; set; } = string.Empty;
    public string DataKind { get; set; } = string.Empty;
    public DateTime CaptureUtc { get; set; }
    public string? TruthTraceId { get; set; }
}

public sealed class FusionComponentEvidenceDto
{
    public string Mode { get; set; } = "Unavailable";
    public FusionObservationDto? Observation { get; set; }
    public FusionObservationDto? PreviousObservation { get; set; }
}

public sealed class FusionTemporalEvidenceDto
{
    public string Domain { get; set; } = "Unknown";
    public DateTime EvaluatedUtc { get; set; }
    public DateTime CohortStartUtc { get; set; }
    public DateTime CohortEndUtc { get; set; }
    public DateTime OldestObservationUtc { get; set; }
    public FusionComponentEvidenceDto HorizontalPosition { get; set; } = new();
    public FusionComponentEvidenceDto VerticalPosition { get; set; } = new();
    public FusionComponentEvidenceDto Yaw { get; set; } = new();
    public FusionComponentEvidenceDto Roll { get; set; } = new();
    public FusionComponentEvidenceDto Pitch { get; set; } = new();
    public FusionComponentEvidenceDto HorizontalVelocity { get; set; } = new();
    public FusionComponentEvidenceDto VerticalVelocity { get; set; } = new();
    public FusionComponentEvidenceDto AngularVelocity { get; set; } = new();
}
