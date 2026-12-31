namespace Hydronom.Simulation.Basin;

/// <summary>Smooth noise from a hash of the grid. The same seed gives the same value at the same place, in any order of asking.</summary>
internal readonly struct BasinNoise(uint seed)
{
    /// <summary>Slope of the noise at a corner of the grid, times the way from there.</summary>
    private double Corner(int x, int y, double dx, double dy)
    {
        unchecked
        {
            uint h = seed ^ (uint)x * 374761393u ^ (uint)y * 668265263u;
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            double a = h * (2 * Math.PI / 4294967296.0);
            return Math.Cos(a) * dx + Math.Sin(a) * dy;
        }
    }

    /// <summary>Value in about -1..1 that changes over about one wavelength.</summary>
    public double At(double x, double y, double wavelength)
    {
        // Turned against the axes, so that no line of the grid shows in the land.
        (x, y) = ((0.8 * x - 0.6 * y) / wavelength, (0.6 * x + 0.8 * y) / wavelength);
        int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y);
        double fx = x - ix, fy = y - iy;
        double a = Corner(ix, iy, fx, fy), b = Corner(ix + 1, iy, fx - 1, fy), c = Corner(ix, iy + 1, fx, fy - 1), d = Corner(ix + 1, iy + 1, fx - 1, fy - 1);
        fx = fx * fx * fx * (fx * (fx * 6 - 15) + 10);
        fy = fy * fy * fy * (fy * (fy * 6 - 15) + 10);
        return 1.5 * (a + (b - a) * fx + (c - a) * fy + (a - b - c + d) * fx * fy);
    }

    public double Sum(double x, double y, double wavelength, int octaves)
    {
        double sum = 0, amplitude = 1, total = 0;
        for (int i = 0; i < octaves; i++, wavelength *= 0.5, amplitude *= 0.5) (sum, total) = (sum + amplitude * At(x + i * 917.3 + 0.31 * i * y, y - i * 551.9 - 0.31 * i * x, wavelength), total + amplitude);
        return sum / total;
    }

    /// <summary>0..1 with sharp crests, as mountain ridges have them.</summary>
    public double Ridge(double x, double y, double wavelength, int octaves)
    {
        double sum = 0, amplitude = 1, total = 0;
        for (int i = 0; i < octaves; i++, wavelength *= 0.5, amplitude *= 0.5)
        {
            double r = 1 - Math.Min(1, 1.3 * Math.Abs(At(x - i * 411.7 - 0.27 * i * y, y + i * 733.1 + 0.27 * i * x, wavelength)));
            (sum, total) = (sum + amplitude * r * r, total + amplitude);
        }
        return sum / total;
    }
}
