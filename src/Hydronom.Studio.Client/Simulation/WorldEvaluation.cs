using Hydronom.Studio.Client.Projects;

namespace Hydronom.Studio.Client.Simulation;

/// <summary>Studio's own reading of a recorded path against gates and zones. The Runtime does not know these objects.</summary>
public sealed record WorldEvaluation(int GatesPassed, int GateCount, bool? StartedInZone, bool? EndedInFinish)
{
    public static WorldEvaluation Of(SimulationRun run)
    {
        var gates = run.World.Where(o => o.Kind == WorldObjectKind.Gate).ToArray();
        bool? Inside(WorldObjectKind kind, int index)
        {
            var zones = run.World.Where(o => o.Kind == kind).ToArray();
            if (zones.Length == 0 || run.Count == 0) return null;
            var p = run[index].Position;
            return zones.Any(z => Math.Sqrt(Math.Pow(p.X - z.X, 2) + Math.Pow(p.Y - z.Y, 2)) <= z.RadiusM);
        }
        return new(gates.Count(g => Passed(run, g)), gates.Length, Inside(WorldObjectKind.StartZone, 0), Inside(WorldObjectKind.FinishZone, run.Count - 1));
    }

    /// <summary>The path crosses the gate line between the posts, in the direction of the gate and below its top.</summary>
    private static bool Passed(SimulationRun run, WorldObject gate)
    {
        var (sin, cos) = Math.SinCos(gate.YawDeg * Math.PI / 180);
        (double Along, double Across, double Up) Local(int i)
        {
            var p = run[i].Position;
            double dx = p.X - gate.X, dy = p.Y - gate.Y;
            return (dx * cos + dy * sin, dy * cos - dx * sin, p.Z - gate.Z);
        }
        for (int i = 1; i < run.Count; i++)
        {
            var (a, b) = (Local(i - 1), Local(i));
            if (a.Along >= 0 || b.Along < 0) continue;
            double t = a.Along / (a.Along - b.Along), across = a.Across + (b.Across - a.Across) * t, up = a.Up + (b.Up - a.Up) * t;
            if (Math.Abs(across) <= gate.WidthM / 2 && up <= gate.HeightM) return true;
        }
        return false;
    }
}
