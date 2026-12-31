namespace Hydronom.Discovery;

internal static class Numerics
{
    public static bool AllFinite(IEnumerable<double> values) => values.All(double.IsFinite);

    public static double Mean(IReadOnlyList<double> values)
    {
        double sum = 0;
        for (int i = 0; i < values.Count; i++)
            sum += values[i];
        return sum / values.Count;
    }

    public static double SampleStd(IReadOnlyList<double> values)
    {
        if (values.Count < 2)
            return double.NaN;
        double mean = Mean(values);
        double acc = 0;
        for (int i = 0; i < values.Count; i++)
        {
            double d = values[i] - mean;
            acc += d * d;
        }
        return Math.Sqrt(acc / (values.Count - 1));
    }

    public static double Median(IReadOnlyList<double> values)
    {
        var copy = values.OrderBy(v => v).ToArray();
        int n = copy.Length;
        if (n == 0)
            return double.NaN;
        return n % 2 == 1 ? copy[n / 2] : 0.5 * (copy[n / 2 - 1] + copy[n / 2]);
    }

    public static (double Intercept, double Slope, double ResidualRms) LinearFit(IReadOnlyList<double> t, IReadOnlyList<double> y)
    {
        int n = t.Count;
        double meanT = Mean(t);
        double meanY = Mean(y);
        double varT = 0;
        double cov = 0;
        for (int i = 0; i < n; i++)
        {
            double dt = t[i] - meanT;
            varT += dt * dt;
            cov += dt * (y[i] - meanY);
        }

        if (varT < 1e-18)
            return (meanY, double.NaN, double.NaN);

        double slope = cov / varT;
        double intercept = meanY - slope * meanT;
        double sse = 0;
        for (int i = 0; i < n; i++)
        {
            double e = y[i] - (intercept + slope * t[i]);
            sse += e * e;
        }

        double rms = Math.Sqrt(sse / Math.Max(1, n - 2));
        return (intercept, slope, rms);
    }

    public static Vector3 Mean(IReadOnlyList<Vector3> values)
    {
        double x = 0, y = 0, z = 0;
        foreach (var v in values)
        {
            x += v.X;
            y += v.Y;
            z += v.Z;
        }
        double n = values.Count;
        return new Vector3(x / n, y / n, z / n);
    }

    public static bool IsStationary(IEnumerable<ScalarSample> samples, double maxSpeed, double maxRate)
    {
        foreach (var s in samples)
        {
            if (s.BodySpeedMps is null || s.BodyAngularRateRadS is null)
                return false;
            if (Math.Abs(s.BodySpeedMps.Value) > maxSpeed || Math.Abs(s.BodyAngularRateRadS.Value) > maxRate)
                return false;
        }
        return true;
    }

    public static bool IsStationary(IEnumerable<VectorSample> samples, double maxSpeed, double maxRate)
    {
        foreach (var s in samples)
        {
            if (s.BodySpeedMps is null || s.BodyAngularRateRadS is null)
                return false;
            if (Math.Abs(s.BodySpeedMps.Value) > maxSpeed || Math.Abs(s.BodyAngularRateRadS.Value) > maxRate)
                return false;
        }
        return true;
    }

    public static double[,] RotationAligning(Vector3 from, Vector3 to)
    {
        var a = from.Normalized();
        var b = to.Normalized();
        var v = Vector3.Cross(a, b);
        double c = Vector3.Dot(a, b);
        if (c > 0.999999)
            return Identity3();
        if (c < -0.999999)
        {
            // 180 deg around any orthogonal axis
            var axis = Math.Abs(a.X) < 0.9 ? new Vector3(1, 0, 0) : new Vector3(0, 1, 0);
            axis = Vector3.Cross(a, axis).Normalized();
            return AxisAngle(axis, Math.PI);
        }

        double s = v.Length;
        var k = new double[,]
        {
            { 0, -v.Z, v.Y },
            { v.Z, 0, -v.X },
            { -v.Y, v.X, 0 }
        };
        var kk = Multiply(k, k);
        var r = Identity3();
        for (int i = 0; i < 3; i++)
        for (int j = 0; j < 3; j++)
            r[i, j] += k[i, j] + kk[i, j] * ((1 - c) / (s * s));
        return r;
    }

    public static Vector3 Apply(double[,] r, Vector3 v) =>
        new(
            r[0, 0] * v.X + r[0, 1] * v.Y + r[0, 2] * v.Z,
            r[1, 0] * v.X + r[1, 1] * v.Y + r[1, 2] * v.Z,
            r[2, 0] * v.X + r[2, 1] * v.Y + r[2, 2] * v.Z);

    public static double[,] Multiply(double[,] a, double[,] b)
    {
        var r = new double[3, 3];
        for (int i = 0; i < 3; i++)
        for (int j = 0; j < 3; j++)
            r[i, j] = a[i, 0] * b[0, j] + a[i, 1] * b[1, j] + a[i, 2] * b[2, j];
        return r;
    }

    public static double[,] Identity3() => new double[,]
    {
        { 1, 0, 0 },
        { 0, 1, 0 },
        { 0, 0, 1 }
    };

    public static double[,] AxisAngle(Vector3 axis, double angle)
    {
        var u = axis.Normalized();
        double c = Math.Cos(angle);
        double s = Math.Sin(angle);
        double t = 1 - c;
        return new double[,]
        {
            { t * u.X * u.X + c, t * u.X * u.Y - s * u.Z, t * u.X * u.Z + s * u.Y },
            { t * u.X * u.Y + s * u.Z, t * u.Y * u.Y + c, t * u.Y * u.Z - s * u.X },
            { t * u.X * u.Z - s * u.Y, t * u.Y * u.Z + s * u.X, t * u.Z * u.Z + c }
        };
    }

    public static (double Roll, double Pitch) RollPitchFromGravity(Vector3 bodyGravity)
    {
        var g = bodyGravity.Normalized();
        double roll = Math.Atan2(g.Y, g.Z);
        double pitch = Math.Atan2(-g.X, Math.Sqrt(g.Y * g.Y + g.Z * g.Z));
        return (roll, pitch);
    }

    public static double Gaussian(Random rng)
    {
        double u1 = 1.0 - rng.NextDouble();
        double u2 = 1.0 - rng.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }
}
