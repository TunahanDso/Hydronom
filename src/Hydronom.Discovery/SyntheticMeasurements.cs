namespace Hydronom.Discovery;

public sealed record SyntheticCalibrationTruth(
    int Seed,
    double GyroBiasX,
    double GyroBiasY,
    double GyroBiasZ,
    double AccelOffsetX,
    double AccelOffsetY,
    double AccelOffsetZ,
    double MagHardIronX,
    double MagHardIronY,
    double MagHardIronZ,
    double MagRadius,
    double PressureOffsetPa,
    double PressureReferencePa,
    double TimeOffsetSeconds,
    double AlignRollRad,
    double AlignPitchRad,
    double NoiseStd,
    double DriftPerSecond);

public static class SyntheticMeasurements
{
    public static SyntheticCalibrationTruth DefaultTruth(int seed) => new(
        Seed: seed,
        GyroBiasX: 0.012,
        GyroBiasY: -0.007,
        GyroBiasZ: 0.021,
        AccelOffsetX: 0.15,
        AccelOffsetY: -0.08,
        AccelOffsetZ: 0.11,
        MagHardIronX: 12.0,
        MagHardIronY: -7.5,
        MagHardIronZ: 4.0,
        MagRadius: 48.0,
        PressureOffsetPa: 35.0,
        PressureReferencePa: 101325.0,
        TimeOffsetSeconds: 0.012,
        AlignRollRad: 0.08,
        AlignPitchRad: -0.05,
        NoiseStd: 0.004,
        DriftPerSecond: 0.0008);

    public static IReadOnlyList<VectorSample> GyroWindow(SyntheticCalibrationTruth truth, int count = 80, double dt = 0.02, bool moving = false, bool suddenBias = false, bool corrupt = false)
    {
        var rng = new Random(truth.Seed + 11);
        var list = new List<VectorSample>(count);
        for (int i = 0; i < count; i++)
        {
            double bz = truth.GyroBiasZ + (suddenBias && i >= count / 2 ? 0.08 : 0.0);
            var value = new Vector3(
                truth.GyroBiasX + truth.NoiseStd * Numerics.Gaussian(rng),
                truth.GyroBiasY + truth.NoiseStd * Numerics.Gaussian(rng),
                bz + truth.NoiseStd * Numerics.Gaussian(rng));
            if (corrupt && i == count / 3)
                value = new Vector3(double.NaN, value.Y, value.Z);
            list.Add(new VectorSample(
                i * dt,
                value,
                moving ? 0.6 : 0.0,
                moving ? 0.1 : 0.0));
        }
        return list;
    }

    public static IReadOnlyList<AccelPoseSample> SixFace(SyntheticCalibrationTruth truth, bool incomplete = false)
    {
        var rng = new Random(truth.Seed + 22);
        AccelPoseSample Face(string name, double x, double y, double z)
        {
            var samples = new List<Vector3>();
            for (int i = 0; i < 20; i++)
            {
                samples.Add(new Vector3(
                    x + truth.AccelOffsetX + 0.01 * Numerics.Gaussian(rng),
                    y + truth.AccelOffsetY + 0.01 * Numerics.Gaussian(rng),
                    z + truth.AccelOffsetZ + 0.01 * Numerics.Gaussian(rng)));
            }
            var mean = Numerics.Mean(samples);
            double vx = Math.Pow(Numerics.SampleStd(samples.Select(s => s.X).ToArray()), 2);
            double vy = Math.Pow(Numerics.SampleStd(samples.Select(s => s.Y).ToArray()), 2);
            double vz = Math.Pow(Numerics.SampleStd(samples.Select(s => s.Z).ToArray()), 2);
            return new AccelPoseSample(name, mean, samples.Count, new Vector3(vx, vy, vz));
        }

        var poses = new List<AccelPoseSample>
        {
            Face("+X", CalibrationEngine.GravityMps2, 0, 0),
            Face("-X", -CalibrationEngine.GravityMps2, 0, 0),
            Face("+Y", 0, CalibrationEngine.GravityMps2, 0),
            Face("-Y", 0, -CalibrationEngine.GravityMps2, 0),
            Face("+Z", 0, 0, CalibrationEngine.GravityMps2),
            Face("-Z", 0, 0, -CalibrationEngine.GravityMps2)
        };
        if (incomplete)
            poses.RemoveAt(poses.Count - 1);
        return poses;
    }

    public static IReadOnlyList<VectorSample> MagnetometerSweep(SyntheticCalibrationTruth truth, bool lowObservability = false)
    {
        var rng = new Random(truth.Seed + 33);
        var list = new List<VectorSample>();
        int n = 72;
        for (int i = 0; i < n; i++)
        {
            double yaw = lowObservability ? 0.1 : (2.0 * Math.PI * i / n);
            double pitch = lowObservability ? 0.0 : (0.6 * Math.Sin(2.0 * Math.PI * i / n));
            var field = new Vector3(
                truth.MagRadius * Math.Cos(pitch) * Math.Cos(yaw),
                truth.MagRadius * Math.Cos(pitch) * Math.Sin(yaw),
                truth.MagRadius * Math.Sin(pitch));
            list.Add(new VectorSample(
                i * 0.05,
                new Vector3(
                    field.X + truth.MagHardIronX + 0.15 * Numerics.Gaussian(rng),
                    field.Y + truth.MagHardIronY + 0.15 * Numerics.Gaussian(rng),
                    field.Z + truth.MagHardIronZ + 0.15 * Numerics.Gaussian(rng)),
                0.0,
                lowObservability ? 0.0 : 0.2));
        }
        return list;
    }

    public static IReadOnlyList<ScalarSample> PressureWindow(SyntheticCalibrationTruth truth, int count = 40)
    {
        var rng = new Random(truth.Seed + 44);
        var list = new List<ScalarSample>(count);
        for (int i = 0; i < count; i++)
        {
            list.Add(new ScalarSample(
                i * 0.05,
                truth.PressureReferencePa + truth.PressureOffsetPa + 1.5 * Numerics.Gaussian(rng),
                0.0,
                0.0));
        }
        return list;
    }

    public static (IReadOnlyList<TimedEvent> Sensor, IReadOnlyList<TimedEvent> Reference) TimeEvents(
        SyntheticCalibrationTruth truth,
        bool delayedUnstable = false)
    {
        var rng = new Random(truth.Seed + 88);
        var sensor = new List<TimedEvent>();
        var reference = new List<TimedEvent>();
        for (int i = 0; i < 10; i++)
        {
            double t = 1.0 + i * 0.5;
            reference.Add(new TimedEvent("ref", t));
            if (i == 4)
                continue; // dropped sensor event
            double jitter = 0.0015 * Numerics.Gaussian(rng);
            double offset = truth.TimeOffsetSeconds + jitter + (delayedUnstable ? 0.05 * i : 0.0);
            sensor.Add(new TimedEvent("sensor", t + offset));
        }
        return (sensor, reference);
    }

    public static VectorSample AlignmentGravity(SyntheticCalibrationTruth truth) =>
        AlignmentWindow(truth, 1)[0];

    public static IReadOnlyList<VectorSample> AlignmentWindow(SyntheticCalibrationTruth truth, int count = 24)
    {
        var rng = new Random(truth.Seed + 77);
        var body = new Vector3(0, 0, CalibrationEngine.GravityMps2);
        var rot = Numerics.Multiply(
            Numerics.AxisAngle(new Vector3(1, 0, 0), truth.AlignRollRad),
            Numerics.AxisAngle(new Vector3(0, 1, 0), truth.AlignPitchRad));
        var sensor = new Vector3(
            rot[0, 0] * body.X + rot[1, 0] * body.Y + rot[2, 0] * body.Z,
            rot[0, 1] * body.X + rot[1, 1] * body.Y + rot[2, 1] * body.Z,
            rot[0, 2] * body.X + rot[1, 2] * body.Y + rot[2, 2] * body.Z);
        var list = new List<VectorSample>(count);
        for (int i = 0; i < count; i++)
        {
            list.Add(new VectorSample(
                i * 0.02,
                new Vector3(
                    sensor.X + 0.01 * Numerics.Gaussian(rng),
                    sensor.Y + 0.01 * Numerics.Gaussian(rng),
                    sensor.Z + 0.01 * Numerics.Gaussian(rng)),
                0, 0));
        }
        return list;
    }

    public static CalibrationRequest BuildRequest(
        CalibrationKind kind,
        string identity,
        string inventoryKey,
        SyntheticCalibrationTruth truth,
        bool includeHoldout)
    {
        var request = BuildCore(kind, identity, inventoryKey, truth);
        if (!includeHoldout)
            return request;
        var holdoutTruth = truth with { Seed = truth.Seed + 7919 };
        return request with { Holdout = BuildCore(kind, identity, inventoryKey, holdoutTruth) };
    }

    private static CalibrationRequest BuildCore(
        CalibrationKind kind,
        string identity,
        string inventoryKey,
        SyntheticCalibrationTruth truth)
    {
        var (sensorEvents, referenceEvents) = TimeEvents(truth);
        return new CalibrationRequest
        {
            Kind = kind,
            DeviceIdentity = identity,
            InventoryKey = inventoryKey,
            Seed = truth.Seed,
            GyroSamples = GyroWindow(truth),
            AccelPoses = SixFace(truth),
            MagSamples = MagnetometerSweep(truth),
            PressureSamples = PressureWindow(truth),
            PressureReferencePa = truth.PressureReferencePa,
            SensorEvents = sensorEvents,
            ReferenceEvents = referenceEvents,
            AlignmentGravityWindow = AlignmentWindow(truth),
            AlignmentMagBody = new Vector3(1, 0, 0),
            AlignmentMagSensor = new Vector3(1, 0, 0),
            NoiseSamples = NoiseWindow(truth),
            DriftSamples = DriftWindow(truth)
        };
    }

    public static IReadOnlyList<ScalarSample> NoiseWindow(SyntheticCalibrationTruth truth, int count = 60)
    {
        var rng = new Random(truth.Seed + 55);
        var list = new List<ScalarSample>(count);
        for (int i = 0; i < count; i++)
            list.Add(new ScalarSample(i * 0.02, truth.NoiseStd * Numerics.Gaussian(rng), 0, 0));
        return list;
    }

    public static IReadOnlyList<ScalarSample> DriftWindow(SyntheticCalibrationTruth truth, int count = 80, double dt = 0.1)
    {
        var rng = new Random(truth.Seed + 66);
        var list = new List<ScalarSample>(count);
        for (int i = 0; i < count; i++)
        {
            double t = i * dt;
            list.Add(new ScalarSample(t, 0.01 + truth.DriftPerSecond * t + 0.0004 * Numerics.Gaussian(rng), 0, 0));
        }
        return list;
    }
}
