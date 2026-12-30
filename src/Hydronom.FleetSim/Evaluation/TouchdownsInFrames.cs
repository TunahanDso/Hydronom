using System.Globalization;
using System.Text.RegularExpressions;
using Hydronom.Simulation.Fleet;

namespace Hydronom.FleetSim.Evaluation;

/// <summary>
/// Finds the hard touchdowns of aircraft in recorded frames. Records from before the world noted them hold the true motion but no contact.
/// The frames are half a second apart. The speed at the ground follows from the last height and speed in the air and from the acceleration between the last two frames,
/// so that an aircraft that still brakes is not taken for one that falls.
/// </summary>
internal sealed partial class TouchdownsInFrames(FleetScenario scenario)
{
    private readonly Dictionary<string, (double T, double Height, double Down, double Acceleration)> _air = [];
    public List<EvidenceContact> Found { get; } = [];

    // Id, position and velocity open the entry of each vehicle, in this order. Reading only them keeps the check of a long record quick.
    [GeneratedRegex("""\{"Id":"([^"]+)","Position":\{"X":([^,]+),"Y":([^,]+),"Z":([^}]+)\},"Velocity":\{"X":[^,]+,"Y":[^,]+,"Z":([^}]+)\}""")]
    private static partial Regex Entry();

    public void Read(double t, string line)
    {
        static double D(Group g) => double.TryParse(g.ValueSpan, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : double.NaN;
        foreach (Match m in Entry().Matches(line))
        {
            string id = m.Groups[1].Value;
            double x = D(m.Groups[2]), y = D(m.Groups[3]), z = D(m.Groups[4]), vz = D(m.Groups[5]), ground = scenario.GroundZ(x, y), height = z - Math.Max(0, ground);
            if (height > 1 || (height > 0.02 && _air.ContainsKey(id))) // Only an aircraft is ever more than a metre above the sea.
            {
                _air[id] = (t, height, -vz, _air.TryGetValue(id, out var b) && t > b.T ? (-vz - b.Down) / (t - b.T) : 0);
                continue;
            }
            if (height > 0.02 || !_air.Remove(id, out var last)) continue;
            double down = Math.Sqrt(Math.Max(0, Math.Max(0, last.Down) * Math.Max(0, last.Down) + 2 * last.Acceleration * last.Height));
            bool sea = scenario.IsSea(x, y);
            if (TouchdownRule.Judge(down, sea) is { } kind) Found.Add(new(t, id, sea ? "sea" : "ground", kind, 0) { ImpactMps = Math.Round(down, 2), FromMotion = true });
        }
    }
}
