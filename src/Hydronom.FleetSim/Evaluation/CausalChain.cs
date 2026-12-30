using System.Globalization;
using System.Text.Json;
using Hydronom.Contracts;

namespace Hydronom.FleetSim.Evaluation;

/// <summary>Prints the recorded chain from the sensors to the drives of one vehicle around one moment.</summary>
public static class CausalChain
{
    public static int Print(string run, string vehicle, double from, double seconds, TextWriter to)
    {
        int found = 0;
        foreach (string line in File.ReadLines(Path.Combine(run, "frames.jsonl")))
        {
            using var frame = JsonDocument.Parse(line);
            double t = frame.RootElement.GetProperty("T").GetDouble();
            if (t < from - 0.01) continue;
            if (t > from + seconds) break;
            foreach (var v in frame.RootElement.GetProperty("Vehicles").EnumerateArray())
                if (v.GetProperty("Id").GetString() == vehicle && v.TryGetProperty("Detail", out var d) && d.ValueKind == JsonValueKind.Object && d.TryGetProperty("Trace", out var x) && x.ValueKind == JsonValueKind.Object)
                {
                    found++;
                    to.WriteLine(Text(x.Deserialize<FleetCausalTraceV1>()!));
                }
        }
        if (found == 0) to.WriteLine($"No chain of {vehicle} between {N(from)} s and {N(from + seconds)} s. Records from before P09 have none.");
        return found > 0 ? 0 : 1;
    }

    public static string Text(FleetCausalTraceV1 t)
    {
        static string W(CausalWrenchV1 w) => $"surge {N(w.Fx)} N, sway {N(w.Fy)} N, heave {N(w.Fz)} N, turn {N(w.Tz)} Nm";
        string[] lines =
        [
            $"{t.Id} at {N(t.AtS)} s",
            .. t.Observations.Select(o => $"  sensor      {o.Part}: {o.Mode}{(o.SampleId is null ? "" : $" {o.SensorId} {o.SampleId} of {N(o.CapturedS ?? double.NaN)} s")}"),
            t.State is { } s ? $"  state       r{s.Revision} of {N(s.AtS ?? double.NaN)} s: ({N(s.X)}, {N(s.Y)}, {N(s.Z)}), heading {N(s.YawDeg)} deg, {N(s.SpeedMps)} m/s, place known to {N(s.PositionStdM)} m" : "  state       none",
            $"  decision    {t.Decision.Activity}{(t.Decision.LocalReason is { } l ? $", on its own: {l}" : "")}{(t.Decision.TwinRisk is { } k ? $", twin: {k}{(t.Decision.TwinActs ? "" : " (not acted on)")}" : "")}",
            $"  task        {t.Task.Id ?? "none"} r{t.Task.Revision}, leg {t.Task.Leg ?? "none"}",
            $"  guidance    {t.Guidance.Mode} {t.Guidance.Reason}: {(t.Guidance.TargetX is { } x ? $"to ({N(x)}, {N(t.Guidance.TargetY ?? double.NaN)}) with {N(t.Guidance.SpeedMps)} m/s" : "no target")}",
            $"  request     {W(t.Request)}",
            $"  limiter     {W(t.Limited)}{(t.Limits.Length > 0 ? " because of " + string.Join(", ", t.Limits) : "")}",
            t.Allocation is { } a ? $"  allocation  command {a.Command} {(a.Succeeded ? "done" : "failed")} in {N(a.ElapsedUs)} us: {string.Join(" ", a.ThrustsN.Select(N))} N{(a.Shares is { } h ? $", drives give {string.Join(" ", h.Select(N))}" : "")}{(a.SaturatedMask != 0 ? ", saturated" : "")}" : "  allocation  none",
            $"  output      {W(t.Output)}",
            t.Motion is { } m ? $"  motion      since {m.Of}, {N(m.Seconds)} s: speed {m.SpeedChangeMps.ToString("+0.00;-0.00;0", CultureInfo.InvariantCulture)} m/s, heading {m.YawChangeDeg.ToString("+0.0;-0.0;0", CultureInfo.InvariantCulture)} deg, {N(m.MovedM)} m" : "  motion      no earlier one to compare with"
        ];
        return string.Join(Environment.NewLine, lines);
    }

    private static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
}
