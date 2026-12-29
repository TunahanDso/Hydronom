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
    public IReadOnlyList<VectorSample>? AlignmentGravityWindow { get; init; }
    public Vector3? AlignmentMagBody { get; init; }
    public Vector3? AlignmentMagSensor { get; init; }
    public IReadOnlyList<ScalarSample>? NoiseSamples { get; init; }
    public IReadOnlyList<ScalarSample>? DriftSamples { get; init; }
    public CalibrationRequest? Holdout { get; init; }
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
            return Reject(request, version, previousRecordId, "DEVICE_IDENTITY_REQUIRED", false, false);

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

    public CalibrationRecord Evaluate(CalibrationRecord candidate, CalibrationRequest? holdout, double maxHoldoutResidual)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        if (candidate.State != CalibrationRecordState.Candidate)
            return candidate;

        if (holdout is null)
        {
            return candidate with
            {
                State = CalibrationRecordState.Rejected,
                Reason = "HOLDOUT_REQUIRED"
            };
        }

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

        double? residual = HoldoutResidual(candidate, holdout);
        if (residual is null || !double.IsFinite(residual.Value) || residual.Value > maxHoldoutResidual)
        {
            return candidate with
            {
                State = CalibrationRecordState.Rejected,
                QualityMetric = residual,
                Reason = "HOLDOUT_QUALITY_FAILED"
            };
        }

        return candidate with
        {
            State = CalibrationRecordState.Validated,
            QualityMetric = residual,
            Reason = "HOLDOUT_QUALITY_ACCEPTED"
        };
    }

    public double? HoldoutResidual(CalibrationRecord candidate, CalibrationRequest holdout)
    {
        switch (candidate.Kind)
        {
            case CalibrationKind.ImuBias:
                if (holdout.GyroSamples is null || holdout.GyroSamples.Count < MinStaticSamples) return null;
                double bx = candidate.Parameters["gyroBiasXRadS"]!.Value;
                double by = candidate.Parameters["gyroBiasYRadS"]!.Value;
                double bz = candidate.Parameters["gyroBiasZRadS"]!.Value;
                return Rms(holdout.GyroSamples.Select(s =>
                {
                    var d = s.Value - new Vector3(bx, by, bz);
                    return d.Length;
                }));
            case CalibrationKind.AccelerometerOffset:
                if (holdout.AccelPoses is null || holdout.AccelPoses.Count < 6) return null;
                double ox = candidate.Parameters["accelOffsetXMps2"]!.Value;
                double oy = candidate.Parameters["accelOffsetYMps2"]!.Value;
                double oz = candidate.Parameters["accelOffsetZMps2"]!.Value;
                double sx = candidate.Parameters["accelScaleX"]!.Value;
                double sy = candidate.Parameters["accelScaleY"]!.Value;
                double sz = candidate.Parameters["accelScaleZ"]!.Value;
                return holdout.AccelPoses.Average(p =>
                {
                    var c = new Vector3(
                        (p.MeanSpecificForce.X - ox) / sx,
                        (p.MeanSpecificForce.Y - oy) / sy,
                        (p.MeanSpecificForce.Z - oz) / sz);
                    return Math.Abs(c.Length - GravityMps2);
                });
            case CalibrationKind.MagnetometerCalibration:
                if (holdout.MagSamples is null || holdout.MagSamples.Count < 20) return null;
                var center = new Vector3(
                    candidate.Parameters["hardIronX"]!.Value,
                    candidate.Parameters["hardIronY"]!.Value,
                    candidate.Parameters["hardIronZ"]!.Value);
                double radius = candidate.Parameters["fieldRadius"]!.Value;
                return Rms(holdout.MagSamples.Select(s => Math.Abs((s.Value - center).Length - radius)));
            case CalibrationKind.PressureOffset:
                if (holdout.PressureSamples is null || holdout.PressureReferencePa is null) return null;
                double po = candidate.Parameters["pressureOffsetPa"]!.Value;
                return Rms(holdout.PressureSamples.Select(s => s.Value - po - holdout.PressureReferencePa.Value));
            case CalibrationKind.SensorTimeOffset:
                if (holdout.SensorEvents is null || holdout.ReferenceEvents is null) return null;
                var matched = MatchEvents(holdout.SensorEvents, holdout.ReferenceEvents);
                if (matched.Count < 5) return null;
                double to = candidate.Parameters["timeOffsetSeconds"]!.Value;
                return Rms(matched.Select(m => m - to));
            case CalibrationKind.CoordinateAlignment:
                if (holdout.AlignmentGravityWindow is null || holdout.AlignmentGravityWindow.Count < 10) return null;
                double roll = candidate.Parameters["rollRad"]!.Value;
                double pitch = candidate.Parameters["pitchRad"]!.Value;
                var r = RotationFromRollPitch(roll, pitch);
                var bodyG = new Vector3(0, 0, GravityMps2);
                return Rms(holdout.AlignmentGravityWindow.Select(s => (Numerics.Apply(r, s.Value) - bodyG).Length));
            case CalibrationKind.NoiseEstimation:
                if (holdout.NoiseSamples is null || holdout.NoiseSamples.Count < MinStaticSamples) return null;
                double expected = candidate.Parameters["noiseStd"]!.Value;
                double observed = DetrendedStd(holdout.NoiseSamples);
                return Math.Abs(observed - expected);
            case CalibrationKind.DriftEstimation:
                if (holdout.DriftSamples is null || holdout.DriftSamples.Count < 20) return null;
                double slope = candidate.Parameters["driftPerSecond"]!.Value;
                double intercept = candidate.Parameters["intercept"]!.Value;
                return Rms(holdout.DriftSamples.Select(s => s.Value - (intercept + slope * s.TimeSeconds)));
            default:
                return null;
        }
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
        if (DetectBiasStep(samples))
            return Reject(request, version, previous, "SUDDEN_BIAS_CHANGE", true, false);

        var xs = samples.Select(s => s.Value.X).ToArray();
        var ys = samples.Select(s => s.Value.Y).ToArray();
        var zs = samples.Select(s => s.Value.Z).ToArray();
        double bx = Numerics.Mean(xs), by = Numerics.Mean(ys), bz = Numerics.Mean(zs);
        double quality = Math.Sqrt((Numerics.SampleStd(xs) * Numerics.SampleStd(xs) + Numerics.SampleStd(ys) * Numerics.SampleStd(ys) + Numerics.SampleStd(zs) * Numerics.SampleStd(zs)) / 3.0);
        int n = samples.Count;
        return Candidate(request, version, previous, new Dictionary<string, double?>
        {
            ["gyroBiasXRadS"] = bx,
            ["gyroBiasYRadS"] = by,
            ["gyroBiasZRadS"] = bz
        }, quality, n - 3, new Dictionary<string, double?>
        {
            ["gyroBiasXRadS"] = Numerics.SampleStd(xs) / Math.Sqrt(n),
            ["gyroBiasYRadS"] = Numerics.SampleStd(ys) / Math.Sqrt(n),
            ["gyroBiasZRadS"] = Numerics.SampleStd(zs) / Math.Sqrt(n)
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

        if (!FaceLooksLike(px.MeanSpecificForce, 0, +1) || !FaceLooksLike(nx.MeanSpecificForce, 0, -1) ||
            !FaceLooksLike(py.MeanSpecificForce, 1, +1) || !FaceLooksLike(ny.MeanSpecificForce, 1, -1) ||
            !FaceLooksLike(pz.MeanSpecificForce, 2, +1) || !FaceLooksLike(nz.MeanSpecificForce, 2, -1))
        {
            return Reject(request, version, previous, "SIX_FACE_PHYSICALLY_INCONSISTENT", true, false);
        }

        double ox = 0.5 * (px.MeanSpecificForce.X + nx.MeanSpecificForce.X);
        double oy = 0.5 * (py.MeanSpecificForce.Y + ny.MeanSpecificForce.Y);
        double oz = 0.5 * (pz.MeanSpecificForce.Z + nz.MeanSpecificForce.Z);
        double sx = 0.5 * (px.MeanSpecificForce.X - nx.MeanSpecificForce.X) / GravityMps2;
        double sy = 0.5 * (py.MeanSpecificForce.Y - ny.MeanSpecificForce.Y) / GravityMps2;
        double sz = 0.5 * (pz.MeanSpecificForce.Z - nz.MeanSpecificForce.Z) / GravityMps2;
        if (Math.Abs(sx) < 0.5 || Math.Abs(sy) < 0.5 || Math.Abs(sz) < 0.5)
            return Reject(request, version, previous, "ACCEL_SCALE_UNIDENTIFIABLE", true, false);

        double residual = (Math.Abs(Math.Abs(sx) - 1) + Math.Abs(Math.Abs(sy) - 1) + Math.Abs(Math.Abs(sz) - 1)) / 3.0;
        double seX = FaceStd(px, nx, 0);
        double seY = FaceStd(py, ny, 1);
        double seZ = FaceStd(pz, nz, 2);
        return Candidate(request, version, previous, new Dictionary<string, double?>
        {
            ["accelOffsetXMps2"] = ox,
            ["accelOffsetYMps2"] = oy,
            ["accelOffsetZMps2"] = oz,
            ["accelScaleX"] = sx,
            ["accelScaleY"] = sy,
            ["accelScaleZ"] = sz
        }, residual, 6, new Dictionary<string, double?>
        {
            ["accelOffsetXMps2"] = seX,
            ["accelOffsetYMps2"] = seY,
            ["accelOffsetZMps2"] = seZ,
            ["accelScaleX"] = seX / GravityMps2,
            ["accelScaleY"] = seY / GravityMps2,
            ["accelScaleZ"] = seZ / GravityMps2
        });
    }

    private CalibrationRecord EstimateMagnetometer(CalibrationRequest request, int version, string? previous)
    {
        var samples = request.MagSamples;
        if (samples is null || samples.Count < 40)
            return Reject(request, version, previous, "INSUFFICIENT_SAMPLES", false, false);
        if (samples.Any(s => !IsFinite(s.Value)))
            return Reject(request, version, previous, "CORRUPT_MEASUREMENT", false, false);
        if (!SphereObservable(samples))
            return Reject(request, version, previous, "LOW_OBSERVABILITY_MAG_COVERAGE", true, false);

        if (!TryFitSphere(samples, out var center, out double radius, out double rms))
            return Reject(request, version, previous, "MAG_SPHERE_FIT_FAILED", true, false);

        int n = samples.Count;
        double se = rms / Math.Sqrt(n);
        return Candidate(request, version, previous, new Dictionary<string, double?>
        {
            ["hardIronX"] = center.X,
            ["hardIronY"] = center.Y,
            ["hardIronZ"] = center.Z,
            ["fieldRadius"] = radius
        }, rms, n - 4, new Dictionary<string, double?>
        {
            ["hardIronX"] = se,
            ["hardIronY"] = se,
            ["hardIronZ"] = se,
            ["fieldRadius"] = se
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

        var values = samples.Select(s => s.Value).ToArray();
        double mean = Numerics.Mean(values);
        double offset = mean - request.PressureReferencePa.Value;
        double std = Numerics.SampleStd(values);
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

        var offsets = MatchEvents(sensor, reference);
        if (offsets.Count < 5)
            return Reject(request, version, previous, "EVENT_MATCHING_FAILED", true, false);

        double median = Numerics.Median(offsets);
        double std = Numerics.SampleStd(offsets);
        if (std > 0.02)
            return Reject(request, version, previous, "DELAYED_OR_UNSTABLE_TIMESTAMPS", true, false);

        return Candidate(request, version, previous, new Dictionary<string, double?>
        {
            ["timeOffsetSeconds"] = median
        }, std, offsets.Count - 1, new Dictionary<string, double?>
        {
            ["timeOffsetSeconds"] = std / Math.Sqrt(offsets.Count)
        });
    }

    private CalibrationRecord EstimateAlignment(CalibrationRequest request, int version, string? previous)
    {
        var window = request.AlignmentGravityWindow;
        if (window is null || window.Count < 10)
            return Reject(request, version, previous, "ALIGNMENT_WINDOW_REQUIRED", false, false);
        if (window.Any(s => !IsFinite(s.Value)))
            return Reject(request, version, previous, "CORRUPT_MEASUREMENT", false, false);
        if (!Numerics.IsStationary(window, MaxStaticSpeedMps, MaxStaticRateRadS))
            return Reject(request, version, previous, "WINDOW_NOT_STATIONARY_REJECTED", false, false);

        var mean = Numerics.Mean(window.Select(s => s.Value).ToArray());
        var bodyGravity = new Vector3(0, 0, GravityMps2);
        var rotation = Numerics.RotationAligning(mean, bodyGravity);
        var (roll, pitch) = RollPitchFromRotation(rotation);
        double residual = Rms(window.Select(s => (Numerics.Apply(rotation, s.Value) - bodyGravity).Length));
        double se = residual / Math.Sqrt(window.Count);

        double? yaw = null;
        if (request.AlignmentMagSensor is not null && request.AlignmentMagBody is not null)
        {
            var magSensor = request.AlignmentMagSensor;
            var magRef = request.AlignmentMagBody;
            var magBody = Numerics.Apply(rotation, magSensor);
            yaw = Math.Atan2(magBody.Y, magBody.X) - Math.Atan2(magRef.Y, magRef.X);
        }

        return Candidate(request, version, previous, new Dictionary<string, double?>
        {
            ["rollRad"] = roll,
            ["pitchRad"] = pitch,
            ["yawRad"] = yaw
        }, residual, window.Count - 2, new Dictionary<string, double?>
        {
            ["rollRad"] = se,
            ["pitchRad"] = se,
            ["yawRad"] = yaw is null ? null : se
        }, identifiable: true, reason: yaw is null ? "YAW_UNOBSERVABLE_WITHOUT_HEADING_REFERENCE" : "CANDIDATE_ESTIMATED");
    }

    private CalibrationRecord EstimateNoise(CalibrationRequest request, int version, string? previous)
    {
        var samples = request.NoiseSamples;
        if (samples is null || samples.Count < MinStaticSamples)
            return Reject(request, version, previous, "INSUFFICIENT_SAMPLES", false, false);
        if (samples.Any(s => !double.IsFinite(s.Value)))
            return Reject(request, version, previous, "CORRUPT_MEASUREMENT", false, false);

        double std = DetrendedStd(samples);
        return Candidate(request, version, previous, new Dictionary<string, double?>
        {
            ["noiseStd"] = std
        }, std, samples.Count - 2, new Dictionary<string, double?>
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

        double meanT = Numerics.Mean(t);
        double sxx = t.Sum(v => (v - meanT) * (v - meanT));
        double slopeSe = fit.ResidualRms / Math.Sqrt(Math.Max(sxx, 1e-18));
        double interceptSe = fit.ResidualRms * Math.Sqrt(1.0 / t.Length + meanT * meanT / Math.Max(sxx, 1e-18));

        return Candidate(request, version, previous, new Dictionary<string, double?>
        {
            ["driftPerSecond"] = fit.Slope,
            ["intercept"] = fit.Intercept
        }, fit.ResidualRms, samples.Count - 2, new Dictionary<string, double?>
        {
            ["driftPerSecond"] = slopeSe,
            ["intercept"] = interceptSe
        });
    }

    private static bool DetectBiasStep(IReadOnlyList<VectorSample> samples)
    {
        int mid = samples.Count / 2;
        foreach (var axis in new Func<VectorSample, double>[] { s => s.Value.X, s => s.Value.Y, s => s.Value.Z })
        {
            var a = samples.Take(mid).Select(axis).ToArray();
            var b = samples.Skip(mid).Select(axis).ToArray();
            double m1 = Numerics.Mean(a), m2 = Numerics.Mean(b);
            double v1 = Math.Pow(Numerics.SampleStd(a), 2), v2 = Math.Pow(Numerics.SampleStd(b), 2);
            double se = Math.Sqrt(v1 / a.Length + v2 / b.Length);
            double t = Math.Abs(m2 - m1) / Math.Max(se, 1e-12);
            if (t > 8.0 && Math.Abs(m2 - m1) > 0.01)
                return true;
        }
        return false;
    }

    private static List<double> MatchEvents(IReadOnlyList<TimedEvent> sensor, IReadOnlyList<TimedEvent> reference)
    {
        var offsets = new List<double>();
        var used = new HashSet<int>();
        foreach (var s in sensor)
        {
            int best = -1;
            double bestAbs = 0.25;
            for (int i = 0; i < reference.Count; i++)
            {
                if (used.Contains(i)) continue;
                double d = Math.Abs(s.TimeSeconds - reference[i].TimeSeconds);
                if (d < bestAbs)
                {
                    bestAbs = d;
                    best = i;
                }
            }
            if (best >= 0)
            {
                used.Add(best);
                offsets.Add(s.TimeSeconds - reference[best].TimeSeconds);
            }
        }
        return offsets;
    }

    private static bool FaceLooksLike(Vector3 mean, int axis, int sign)
    {
        double[] v = { mean.X, mean.Y, mean.Z };
        if (Math.Sign(v[axis]) != sign && Math.Abs(v[axis]) > 1.0) return false;
        if (Math.Abs(v[axis]) < 0.6 * GravityMps2) return false;
        for (int i = 0; i < 3; i++)
        {
            if (i != axis && Math.Abs(v[i]) > 0.4 * GravityMps2)
                return false;
        }
        return true;
    }

    private static double FaceStd(AccelPoseSample plus, AccelPoseSample minus, int axis)
    {
        double n = Math.Max(1, plus.SampleCount + minus.SampleCount);
        return 0.02 / Math.Sqrt(n) + 0.25 * Math.Abs(Axis(plus.MeanSpecificForce, axis) + Axis(minus.MeanSpecificForce, axis)) / Math.Sqrt(n);
    }

    private static double Axis(Vector3 v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;

    private static bool SphereObservable(IReadOnlyList<VectorSample> samples)
    {
        var mean = Numerics.Mean(samples.Select(s => s.Value).ToArray());
        double cxx = 0, cyy = 0, czz = 0;
        foreach (var s in samples)
        {
            var d = s.Value - mean;
            cxx += d.X * d.X;
            cyy += d.Y * d.Y;
            czz += d.Z * d.Z;
        }
        double min = Math.Min(cxx, Math.Min(cyy, czz)) / samples.Count;
        double max = Math.Max(cxx, Math.Max(cyy, czz)) / samples.Count;
        return min > 20.0 && min / Math.Max(max, 1e-9) > 0.05;
    }

    private static bool TryFitSphere(IReadOnlyList<VectorSample> samples, out Vector3 center, out double radius, out double rms)
    {
        // Linear LS: x^2+y^2+z^2 = 2 cx x + 2 cy y + 2 cz z + (r^2-c·c)
        int n = samples.Count;
        var ata = new double[4, 4];
        var atb = new double[4];
        foreach (var s in samples)
        {
            double x = s.Value.X, y = s.Value.Y, z = s.Value.Z;
            double[] row = { 2 * x, 2 * y, 2 * z, 1 };
            double b = x * x + y * y + z * z;
            for (int i = 0; i < 4; i++)
            {
                atb[i] += row[i] * b;
                for (int j = 0; j < 4; j++)
                    ata[i, j] += row[i] * row[j];
            }
        }

        if (!Solve4(ata, atb, out var sol))
        {
            center = new Vector3(0, 0, 0);
            radius = 0;
            rms = double.NaN;
            return false;
        }

        center = new Vector3(sol[0], sol[1], sol[2]);
        double r2 = sol[3] + center.X * center.X + center.Y * center.Y + center.Z * center.Z;
        if (r2 <= 1) 
        {
            radius = 0;
            rms = double.NaN;
            return false;
        }
        radius = Math.Sqrt(r2);
        var fittedCenter = center;
        double fittedRadius = radius;
        rms = Math.Sqrt(samples.Average(s => Math.Pow((s.Value - fittedCenter).Length - fittedRadius, 2)));
        return double.IsFinite(rms);
    }

    private static bool Solve4(double[,] a, double[] b, out double[] x)
    {
        x = new double[4];
        var m = new double[4, 5];
        for (int i = 0; i < 4; i++)
        {
            for (int j = 0; j < 4; j++) m[i, j] = a[i, j];
            m[i, 4] = b[i];
        }
        for (int col = 0; col < 4; col++)
        {
            int pivot = col;
            for (int r = col + 1; r < 4; r++)
                if (Math.Abs(m[r, col]) > Math.Abs(m[pivot, col])) pivot = r;
            if (Math.Abs(m[pivot, col]) < 1e-12) return false;
            if (pivot != col)
            {
                for (int c = col; c < 5; c++)
                    (m[col, c], m[pivot, c]) = (m[pivot, c], m[col, c]);
            }
            double diag = m[col, col];
            for (int c = col; c < 5; c++) m[col, c] /= diag;
            for (int r = 0; r < 4; r++)
            {
                if (r == col) continue;
                double f = m[r, col];
                for (int c = col; c < 5; c++) m[r, c] -= f * m[col, c];
            }
        }
        for (int i = 0; i < 4; i++) x[i] = m[i, 4];
        return x.All(double.IsFinite);
    }

    private static double[,] RotationFromRollPitch(double roll, double pitch)
    {
        return Numerics.Multiply(
            Numerics.AxisAngle(new Vector3(1, 0, 0), roll),
            Numerics.AxisAngle(new Vector3(0, 1, 0), pitch));
    }

    private static (double Roll, double Pitch) RollPitchFromRotation(double[,] rBodyFromSensor)
    {
        // R maps sensor gravity to body. Extract roll/pitch of the inverse mapping of body Z.
        var sensorG = new Vector3(rBodyFromSensor[2, 0], rBodyFromSensor[2, 1], rBodyFromSensor[2, 2]) * GravityMps2;
        return Numerics.RollPitchFromGravity(sensorG);
    }

    private static double DetrendedStd(IReadOnlyList<ScalarSample> samples)
    {
        var t = samples.Select(s => s.TimeSeconds).ToArray();
        var y = samples.Select(s => s.Value).ToArray();
        var fit = Numerics.LinearFit(t, y);
        if (!double.IsFinite(fit.Slope))
            return Numerics.SampleStd(y);
        var resid = new double[samples.Count];
        for (int i = 0; i < samples.Count; i++)
            resid[i] = y[i] - (fit.Intercept + fit.Slope * t[i]);
        return Numerics.SampleStd(resid);
    }

    private static double Rms(IEnumerable<double> values)
    {
        var arr = values.ToArray();
        return Math.Sqrt(arr.Average(v => v * v));
    }

    private static bool IsFinite(Vector3 v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    private static CalibrationRecord Candidate(
        CalibrationRequest request, int version, string? previous,
        Dictionary<string, double?> parameters, double quality, int dof,
        Dictionary<string, double?> std, bool identifiable = true, string reason = "CANDIDATE_ESTIMATED")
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
        CalibrationRequest request, int version, string? previous, string reason, bool dataSufficient, bool identifiable)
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
