using Hydronom.Core.Domain;

namespace Hydronom.Core.Fleet.Operation;

/// <summary>The way of somebody whom a river carries, as a line of points from upstream to downstream.</summary>
public static class StreamLine
{
    /// <summary>Where the river has somebody who was seen at a place, this many meters farther on. Who was beside the line stays as far beside it. Beyond its end the last direction goes on.</summary>
    public static Vec3 Carry(IReadOnlyList<Vec3> line, Vec3 seen, double meters)
    {
        if (line.Count < 2 || !(meters > 0)) return seen;
        double least = double.PositiveInfinity, rest = 0;
        int at = 0;
        Vec3 beside = Vec3.Zero;
        for (int i = 0; i + 1 < line.Count; i++)
        {
            double dx = line[i + 1].X - line[i].X, dy = line[i + 1].Y - line[i].Y, l = Math.Sqrt(dx * dx + dy * dy);
            if (l < 1e-6) continue;
            double u = Math.Clamp(((seen.X - line[i].X) * dx + (seen.Y - line[i].Y) * dy) / l, 0, l), x = line[i].X + u / l * dx, y = line[i].Y + u / l * dy, d = Math.Pow(seen.X - x, 2) + Math.Pow(seen.Y - y, 2);
            if (d < least) (least, at, rest, beside) = (d, i, u + meters, new(seen.X - x, seen.Y - y, 0));
        }
        for (int i = at; ; i++)
        {
            double dx = line[i + 1].X - line[i].X, dy = line[i + 1].Y - line[i].Y, l = Math.Sqrt(dx * dx + dy * dy);
            if (rest > l && i + 2 < line.Count) { rest -= l; continue; }
            if (l < 1e-6) return seen;
            return new(line[i].X + rest / l * dx + beside.X, line[i].Y + rest / l * dy + beside.Y, seen.Z);
        }
    }
}
