using System.Text.Json;

namespace Hydronom.Discovery;

public sealed record CalibrationRequest
{
    public required CalibrationKind Kind { get; init; }
    public required string DeviceIdentity { get; init; }
    public required string InventoryKey { get; init; }
    public int Seed { get; init; }
    public IReadOnlyList<VectorSample>? GyroSamples { get; init; }
    public IReadOnlyList<AccelPoseSample>? AccelPoses { get; init; }
    public IReadOnlyList<VectorSample>? MagSamples { get; init; }
    public IReadOnlyList<ScalarSample>? PressureSamples { get; init; }
    public double? PressureReferencePa { get; init; }
    public IReadOnlyList<TimedEvent>? SensorEvents { get; init; }
    public IReadOnlyList<TimedEvent>? ReferenceEvents { get; init; }
    public VectorSample? AlignmentGravity { get; init; }
    public Vector3? AlignmentMagBody { get; init; }
    public Vector3? AlignmentMagSensor { get; init; }
    public IReadOnlyList<ScalarSample>? NoiseSamples { get; init; }
    public IReadOnlyList<ScalarSample>? DriftSamples { get; init; }
    public TimeSpan Validity { get; init; } = TimeSpan.FromHours(24);
    public DateTimeOffset NowUtc { get; init; } = DateTimeOffset.UnixEpoch.AddYears(56);
}

public sealed record AccelPoseSample(string Face, Vector3 MeanSpecificForce, int SampleCount);

public sealed class CalibrationEngine
{
    public const double GravityMps2 = 9.80665;
    public const int MinStaticSamples = 20;
    public const double MaxStaticSpeedMps = 0.03;
    public const double MaxStaticRateRadS = 0.02;

    public CalibrationRecord Estimate(CalibrationRequest request, int version, string? previousRecordId)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.DeviceIdentity))
        {
            return Reject(request, version, previousRecordId, "DEVICE_IDENTITY_REQUIRED",
                dataSufficient: false, identifiable: false);
        }

        return request.Kind switch
        {
            CalibrationKind.ImuBias => EstimateImuBias(request, version, previousRecordId),
            CalibrationKind.AccelerometerOffset => EstimateAccelOffset(request, version, previousRecordId),
            CalibrationKind.MagnetometerCalibration => EstimateMagnetometer(request, version, previousRecordId),
            CalibrationKind.PressureOffset => EstimatePressure(request, version, previousRecordId),
            CalibrationKind.SensorTimeOffset => EstimateTimeOffset(request, version, previousRecordId),
            CalibrationKind.CoordinateAlignment => EstimateAlignment(request, version, previousRecordId),
            CalibrationKind.NoiseEstimation => EstimateNoise(request, version, previousRecordId),
            CalibrationKind.DriftEstimation => EstimateDrift(request, version, previousRecordId),
            _ => Reject(request, version, previousRecordId, "UNKNOWN_CALIBRATION_KIND", false, false)
        };
    }

    public CalibrationRecord Evaluate(CalibrationRecord candidate, double? holdoutQuality, double maxHoldoutQuality)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        if (candidate.State != CalibrationRecordState.Candidate)
            return candidate;

        bool missingRequired = candidate.Parameters.Count == 0 ||
            candidate.Parameters.Any(kv => kv.Value is null && kv.Key != "yawRad");
        if (!candidate.DataSufficient || !candidate.Identifiable || missingRequired)
        {
            return candidate with
            {
                State = CalibrationRecordState.Rejected,
                Reason = "EVALUATION_REJECTED_INCOMPLETE_CANDIDATE"
            };
        }

        if (holdoutQuality is null || !double.IsFinite(holdoutQuality.Value) || holdoutQuality.Value > maxHoldoutQuality)
        {
            return candidate with
            {
                State = CalibrationRecordState.Rejected,
                QualityMetric = holdoutQuality,
                Reason = "HOLDOUT_QUALITY_FAILED"
            };
        }

        return candidate with
        {
            State = CalibrationRecordState.Validated,
            QualityMetric = holdoutQuality,
            Reason = "HOLDOUT_QUALITY_ACCEPTED"
        };
    }

    private CalibrationRecord EstimateImuBias(CalibrationRequest request, int version, string? previous)
    {
        var samples = request.GyroSamples;
        if (samples is null || samples.Count < MinStaticSamples)
            return Reject(request, version, previous, "INSUFFICIENT_SAMPLES", false, false);
        if (samples.Any(s => !IsFinite(s.Value)))
            return Reject(request, version, previous, "CORRUPT_MEASUREMENT", false, false);
        if (!Numerics.IsStationary(samples, MaxStaticSpeedMps, MaxStaticRateRadS))
            return Reject(request, version, previous, "WINDOW_NOT_STATIONARY_REJECTED", false, false);
        if (DetectBiasStep(samples.Select(s => s.Value.Z).ToArray()))
            return Reject(request, version, previous, "SUDDEN_BIAS_CHANGE", true, false);

        var bx = Numerics.Mean(samples.Select(s => s.Value.X).ToArray());
        var by = Numerics.Mean(samples.Select(s => s.Value.Y).ToArray());
        var bz = Numerics.Mean(samples.Select(s => s.Value.Z).ToArray());
        var quality = Numerics.SampleStd(samples.Select(s => s.Value.Z - bz).ToArray());

        return Candidate(request, version, previous, new Dictionary<string, double?>
        {
            ["gyroBiasXRadS"] = bx,
            ["gyroBiasYRadS"] = by,
            ["gyroBiasZRadS"] = bz
        }, quality, samples.Count - 3, new Dictionary<string, double?>
        {
            ["gyroBiasXRadS"] = Numerics.SampleStd(samples.Select(s => s.Value.X).ToArray()) / Math.Sqrt(samples.Count),
            ["gyroBiasYRadS"] = Numerics.SampleStd(samples.Select(s => s.Value.Y).ToArray()) / Math.Sqrt(samples.Count),
            ["gyroBiasZRadS"] = Numerics.SampleStd(samples.Select(s => s.Value.Z).ToArray()) / Math.Sqrt(samples.Count)
        });
    }

    private CalibrationRecord EstimateAccelOffset(CalibrationRequest request, int version, string? previous)
    {
        var poses = request.AccelPoses;
        if (poses is null || poses.Count < 6)
            return Reject(request, version, previous, "INSUFFICIENT_ORIENTATIONS", false, false);
        if (poses.Any(p => !IsFinite(p.MeanSpecificForce) || p.SampleCount < 5))
            return Reject(request, version, previous, "CORRUPT_OR_SHORT_POSE", false, false);

        AccelPoseSample? Face(string name) =>
            poses.FirstOrDefault(p => string.Equals(p.Face, name, StringComparison.OrdinalIgnoreCase));

        var px = Face("+X"); var nx = Face("-X");
        var py = Face("+Y"); var ny = Face("-Y");
        var pz = Face("+Z"); var nz = Face("-Z");
        if (px is null || nx is null || py is null || ny is null || pz is null || nz is null)
            return Reject(request, version, previous, "SIX_FACE_SET_INCOMPLETE", false, false);

        double ox = 0.5 * (px.MeanSpecificForce.X + nx.MeanSpecificForce.X);
        double oy = 0.5 * (py.MeanSpecificForce.Y + ny.MeanSpecificForce.Y);
        double oz = 0.5 * (pz.MeanSpecificForce.Z + nz.MeanSpecificForce.Z);
        double scaleX = 0.5 * (px.MeanSpecificForce.X - nx.MeanSpecificForce.X) / GravityMps2;
        double residual = Math.Abs(Math.Abs(scaleX) - 1.0);

        return Candidate(request, version, previous, new Dictionary<string, double?>
        {
            ["accelOffsetXMps2"] = ox,
            ["accelOffsetYMps2"] = oy,
            ["accelOffsetZMps2"] = oz
        }, residual, 3, new Dictionary<string, double?>
        {
            ["accelOffsetXMps2"] = 0.01,
            ["accelOffsetYMps2"] = 0.01,
            ["accelOffsetZMps2"] = 0.01
        });
    }

    private CalibrationRecord EstimateMagnetometer(CalibrationRequest request, int version, string? previous)
    {
        var samples = request.MagSamples;
        if (samples is null || samples.Count < 40)
            return Reject(request, version, previous, "INSUFFICIENT_SAMPLES", false, false);
        if (samples.Any(s => !IsFinite(s.Value)))
            return Reject(request, version, previous, "CORRUPT_MEASUREMENT", false, false);

        double minX = samples.Min(s => s.Value.X), maxX = samples.Max(s => s.Value.X);
        double minY = samples.Min(s => s.Value.Y), maxY = samples.Max(s => s.Value.Y);
        double minZ = samples.Min(s => s.Value.Z), maxZ = samples.Max(s => s.Value.Z);
        double rx = maxX - minX, ry = maxY - minY, rz = maxZ - minZ;
        if (rx < 20 || ry < 20 || rz < 20)
            return Reject(request, version, previous, "LOW_OBSERVABILITY_MAG_COVERAGE", true, false);

        double ox = 0.5 * (maxX + minX);
        double oy = 0.5 * (maxY + minY);
        double oz = 0.5 * (maxZ + minZ);
        var radii = samples.Select(s => new Vector3(s.Value.X - ox, s.Value.Y - oy, s.Value.Z - oz).Length).ToArray();
        double quality = Numerics.SampleStd(radii);

        return Candidate(request, version, previous, new Dictionary<string, double?>
        {
            ["hardIronX"] = ox,
            ["hardIronY"] = oy,
            ["hardIronZ"] = oz,
            ["fieldRadius"] = Numerics.Mean(radii)
        }, quality, samples.Count - 4, new Dictionary<string, double?>
        {
            ["hardIronX"] = quality / Math.Sqrt(samples.Count),
            ["hardIronY"] = quality / Math.Sqrt(samples.Count),
            ["hardIronZ"] = quality / Math.Sqrt(samples.Count),
            ["fieldRadius"] = quality / Math.Sqrt(samples.Count)
        });
    }

    private CalibrationRecord EstimatePressure(CalibrationRequest request, int version, string? previous)
    {
        var samples = request.PressureSamples;
        if (samples is null || samples.Count < MinStaticSamples)
            return Reject(request, version, previous, "INSUFFICIENT_SAMPLES", false, false);
        if (request.PressureReferencePa is null || !double.IsFinite(request.PressureReferencePa.Value))
            return Reject(request, version, previous, "PRESSURE_REFERENCE_REQUIRED", false, false);
        if (samples.Any(s => !double.IsFinite(s.Value)))
            return Reject(request, version, previous, "CORRUPT_MEASUREMENT", false, false);
        if (!Numerics.IsStationary(samples, MaxStaticSpeedMps, MaxStaticRateRadS))
            return Reject(request, version, previous, "WINDOW_NOT_STATIONARY_REJECTED", false, false);

        double mean = Numerics.Mean(samples.Select(s => s.Value).ToArray());
        double offset = mean - request.PressureReferencePa.Value;
        double std = Numerics.SampleStd(samples.Select(s => s.Value).ToArray());
        return Candidate(request, version, previous, new Dictionary<string, double?>
        {
            ["pressureOffsetPa"] = offset
        }, std, samples.Count - 1, new Dictionary<string, double?>
        {
            ["pressureOffsetPa"] = std / Math.Sqrt(samples.Count)
        });
    }

    private CalibrationRecord EstimateTimeOffset(CalibrationRequest request, int version, string? previous)
    {
        var sensor = request.SensorEvents;
        var reference = request.ReferenceEvents;
        if (sensor is null || reference is null || sensor.Count < 5 || reference.Count < 5)
            return Reject(request, version, previous, "INSUFFICIENT_EVENTS", false, false);
        if (sensor.Any(e => !double.IsFinite(e.TimeSeconds)) || reference.Any(e => !double.IsFinite(e.TimeSeconds)))
            return Reject(request, version, previous, "CORRUPT_MEASUREMENT", false, false);

        int n = Math.Min(sensor.Count, reference.Count);
        var offsets = new double[n];
        for (int i = 0; i < n; i++)
            offsets[i] = sensor[i].TimeSeconds - reference[i].TimeSeconds;

        double median = Numerics.Median(offsets);
        double std = Numerics.SampleStd(offsets);
        if (std > 0.02)
            return Reject(request, version, previous, "DELAYED_OR_UNSTABLE_TIMESTAMPS", true, false);

        return Candidate(request, version, previous, new Dictionary<string, double?>
        {
            ["timeOffsetSeconds"] = median
        }, std, n - 1, new Dictionary<string, double?>
        {
            ["timeOffsetSeconds"] = std / Math.Sqrt(n)
        });
    }

    private CalibrationRecord EstimateAlignment(CalibrationRequest request, int version, string? previous)
    {
        if (request.AlignmentGravity is null)
            return Reject(request, version, previous, "GRAVITY_OBSERVATION_REQUIRED", false, false);
        var g = request.AlignmentGravity;
        if (!IsFinite(g.Value))
            return Reject(request, version, previous, "CORRUPT_MEASUREMENT", false, false);
        if (g.BodySpeedMps is null || Math.Abs(g.BodySpeedMps.Value) > MaxStaticSpeedMps)
            return Reject(request, version, previous, "WINDOW_NOT_STATIONARY_REJECTED", false, false);

        var bodyGravity = new Vector3(0, 0, GravityMps2);
        var rotation = Numerics.RotationAligning(g.Value, bodyGravity);
        var aligned = Numerics.Apply(rotation, g.Value);
        var (roll, pitch) = Numerics.RollPitchFromGravity(g.Value);
        double? yaw = null;
        bool yawIdentifiable = false;
        if (request.AlignmentMagSensor is not null && request.AlignmentMagBody is not null)
        {
            var magSensor = request.AlignmentMagSensor;
            var magRef = request.AlignmentMagBody;
            var magBody = Numerics.Apply(rotation, magSensor);
            yaw = Math.Atan2(magBody.Y, magBody.X) - Math.Atan2(magRef.Y, magRef.X);
            yawIdentifiable = true;
        }

        if (!yawIdentifiable)
        {
            // Gravity determines roll/pitch; yaw stays unobservable and is stored as null.
            return Candidate(request, version, previous, new Dictionary<string, double?>
            {
                ["rollRad"] = roll,
                ["pitchRad"] = pitch,
                ["yawRad"] = null
            }, (aligned - bodyGravity).Length, 2, new Dictionary<string, double?>
            {
                ["rollRad"] = 0.01,
                ["pitchRad"] = 0.01,
                ["yawRad"] = null
            }, identifiable: true, reason: "YAW_UNOBSERVABLE_WITHOUT_HEADING_REFERENCE");
        }

        return Candidate(request, version, previous, new Dictionary<string, double?>
        {
            ["rollRad"] = roll,
            ["pitchRad"] = pitch,
            ["yawRad"] = yaw
        }, (aligned - bodyGravity).Length, 3, new Dictionary<string, double?>
        {
            ["rollRad"] = 0.01,
            ["pitchRad"] = 0.01,
            ["yawRad"] = 0.02
        });
    }

    private CalibrationRecord EstimateNoise(CalibrationRequest request, int version, string? previous)
    {
        var samples = request.NoiseSamples;
        if (samples is null || samples.Count < MinStaticSamples)
            return Reject(request, version, previous, "INSUFFICIENT_SAMPLES", false, false);
        if (samples.Any(s => !double.IsFinite(s.Value)))
            return Reject(request, version, previous, "CORRUPT_MEASUREMENT", false, false);

        double std = Numerics.SampleStd(samples.Select(s => s.Value).ToArray());
        return Candidate(request, version, previous, new Dictionary<string, double?>
        {
            ["noiseStd"] = std
        }, std, samples.Count - 1, new Dictionary<string, double?>
        {
            ["noiseStd"] = std / Math.Sqrt(2.0 * (samples.Count - 1))
        });
    }

    private CalibrationRecord EstimateDrift(CalibrationRequest request, int version, string? previous)
    {
        var samples = request.DriftSamples;
        if (samples is null || samples.Count < 30)
            return Reject(request, version, previous, "INSUFFICIENT_SAMPLES", false, false);
        if (samples.Any(s => !double.IsFinite(s.Value) || !double.IsFinite(s.TimeSeconds)))
            return Reject(request, version, previous, "CORRUPT_MEASUREMENT", false, false);
        if (!Numerics.IsStationary(samples, MaxStaticSpeedMps, MaxStaticRateRadS))
            return Reject(request, version, previous, "WINDOW_NOT_STATIONARY_REJECTED", false, false);

        double duration = samples[^1].TimeSeconds - samples[0].TimeSeconds;
        if (duration < 5.0)
            return Reject(request, version, previous, "LOW_OBSERVABILITY_SHORT_WINDOW", true, false);

        var t = samples.Select(s => s.TimeSeconds).ToArray();
        var y = samples.Select(s => s.Value).ToArray();
        var fit = Numerics.LinearFit(t, y);
        if (!double.IsFinite(fit.Slope))
            return Reject(request, version, previous, "DRIFT_NOT_IDENTIFIABLE", true, false);

        return Candidate(request, version, previous, new Dictionary<string, double?>
        {
            ["driftPerSecond"] = fit.Slope,
            ["intercept"] = fit.Intercept
        }, fit.ResidualRms, samples.Count - 2, new Dictionary<string, double?>
        {
            ["driftPerSecond"] = fit.ResidualRms / Math.Max(duration, 1e-6),
            ["intercept"] = fit.ResidualRms
        });
    }

    private static bool DetectBiasStep(double[] values)
    {
        if (values.Length < 20)
            return false;
        int mid = values.Length / 2;
        double m1 = Numerics.Mean(values.Take(mid).ToArray());
        double m2 = Numerics.Mean(values.Skip(mid).ToArray());
        double s1 = Numerics.SampleStd(values.Take(mid).ToArray());
        double s2 = Numerics.SampleStd(values.Skip(mid).ToArray());
        double pooled = Math.Sqrt(0.5 * (s1 * s1 + s2 * s2));
        return Math.Abs(m2 - m1) > Math.Max(0.01, 6.0 * pooled);
    }

    private static bool IsFinite(Vector3 v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    private static CalibrationRecord Candidate(
        CalibrationRequest request,
        int version,
        string? previous,
        Dictionary<string, double?> parameters,
        double quality,
        int dof,
        Dictionary<string, double?> std,
        bool identifiable = true,
        string reason = "CANDIDATE_ESTIMATED")
    {
        return new CalibrationRecord
        {
            RecordId = $"{request.InventoryKey}:{request.Kind}:v{version}",
            DeviceIdentity = request.DeviceIdentity,
            InventoryKey = request.InventoryKey,
            Kind = request.Kind,
            State = CalibrationRecordState.Candidate,
            Version = version,
            Parameters = parameters,
            QualityMetric = quality,
            DataSufficient = true,
            Identifiable = identifiable,
            Uncertainty = new CalibrationUncertainty(std, quality, Math.Max(0, dof)),
            CreatedUtc = request.NowUtc,
            ValidUntilUtc = request.NowUtc + request.Validity,
            Seed = request.Seed,
            ConfigurationJson = JsonSerializer.Serialize(new { Kind = request.Kind.ToString(), request.Seed, request.DeviceIdentity }),
            Reason = reason,
            PreviousRecordId = previous
        };
    }

    private static CalibrationRecord Reject(
        CalibrationRequest request,
        int version,
        string? previous,
        string reason,
        bool dataSufficient,
        bool identifiable)
    {
        return new CalibrationRecord
        {
            RecordId = $"{request.InventoryKey}:{request.Kind}:v{version}",
            DeviceIdentity = request.DeviceIdentity,
            InventoryKey = request.InventoryKey,
            Kind = request.Kind,
            State = CalibrationRecordState.Rejected,
            Version = version,
            Parameters = new Dictionary<string, double?>(StringComparer.Ordinal),
            QualityMetric = null,
            DataSufficient = dataSufficient,
            Identifiable = identifiable,
            Uncertainty = null,
            CreatedUtc = request.NowUtc,
            ValidUntilUtc = null,
            Seed = request.Seed,
            ConfigurationJson = JsonSerializer.Serialize(new { Kind = request.Kind.ToString(), request.Seed, request.DeviceIdentity }),
            Reason = reason,
            PreviousRecordId = previous
        };
    }
}
