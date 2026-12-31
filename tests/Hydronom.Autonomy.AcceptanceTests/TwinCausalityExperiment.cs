using System.Globalization;
using System.Text.Json;
using Hydronom.Core.Vehicles;
using Hydronom.Simulation.DigitalTwin;
using Xunit;

namespace Hydronom.Autonomy.AcceptanceTests;

/// <summary>
/// Does the twin change anything, and is it for the better? A boat whose real mass, inertia and drag differ from its profile sails the same mission with every
/// way to learn (Fixed, Passive, Active) and every way to use the twin. Each run is compared tick by tick with the run without a twin that has the same seed.
/// The outcome may be negative. The test only fails when an experiment did not run or a rule of the twin was broken.
/// </summary>
public sealed partial class AutonomousCommissioningAc15To20AcceptanceTests
{
    private sealed class TwinExperimentFactAttribute : FactAttribute
    {
        public TwinExperimentFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HYDRONOM_TWIN_EXPERIMENT_OUTPUT")))
                Skip = "Set HYDRONOM_TWIN_EXPERIMENT_OUTPUT to a CSV file (about one minute).";
        }
    }

    private sealed record Tick(long N, string Decision, double[] Command, double[] Achieved, double[] State, double StepWh, double PredictedWh, (long Tick, double X, double Y)? Forecast);
    private sealed record TwinRun(int Seed, string Battery, string Arm, string Use, Tick[] Ticks, string Status, double Seconds, double EnergyWh, double RemainingWh, long TruthReads, long PhysicalOutputs, long HydRustCommands);

    [TwinExperimentFact]
    public async Task TwinCausality_FixedPassiveActive_AgainstNoTwin()
    {
        string root = FindRepoRoot(), hydRust = ResolveHydRustHostBinary(root), bin = Path.Combine(root, "src", "Hydronom.Runtime", "bin", "Release", "net8.0");
        string dll = Path.Combine(bin, "Hydronom.Runtime.dll"), profiles = Path.Combine(root, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
        var boat = new VehicleProfileJsonLoader().LoadProfilesFromRoot(profiles, failOnInvalid: true).Single(p => p.Identity.ProfileId == "hydronom_usv_mavera_2026");
        using var slots = new SemaphoreSlim(Math.Max(1, Environment.ProcessorCount / 3));

        async Task<TwinRun> Sail(int seed, string battery, double batteryWh, string arm, TwinDynamicsOverride? model, string use)
        {
            await slots.WaitAsync();
            try
            {
                string raw = "";
                await ExecuteRealHiddenPlantSilSessionAsync(bin, dll, profiles, hydRust, boat, use == "Off" ? "Disabled" : use == "Shadow" ? "Shadow" : "PredictiveAdvisory",
                    batteryWh, "GoToPoint", 15, 12, 0, ticks: 1200, seed, windNorthMps: null, 1.40, 1.45, 1.60, 1.50, model,
                    configure: (config, twin) =>
                    {
                        twin["AdaptiveControlFromActiveTwin"] = use == "Integrated" ? "true" : "false";
                        config["SilSession"] = new { LongMission = true, TaskName = "GoToPoint", Waypoints = new[] { new { X = "15", Y = "12", Z = "0" } }, MaxSimSeconds = "60",
                            EmitPerTick = true, Arm = true, InitialBatteryWh = batteryWh.ToString(CultureInfo.InvariantCulture) };
                    }, readRaw: text => raw = text);
                var lines = raw.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => l.StartsWith('{')).Select(l => JsonDocument.Parse(l).RootElement).ToArray();
                static double D(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : double.NaN;
                var ticks = lines.Where(l => l.TryGetProperty("tick", out _)).Select(l => new Tick(l.GetProperty("tick").GetInt64(),
                    l.GetProperty("consumedIntentKind").GetString() + "/" + (l.GetProperty("consumedIntentReason").GetString() == "SIL_ENERGY_RESERVE" ? "SIL_ENERGY_RESERVE" : "PLAN"),
                    [D(l, "desiredFx"), D(l, "desiredTz")], [D(l, "achievedFx"), D(l, "achievedTz")], [D(l, "posX"), D(l, "posY"), D(l, "yawDeg")], D(l, "energyStepWh"), D(l, "predictedTrackEnergyWh"),
                    l.GetProperty("detail").TryGetProperty("Forecasts", out var f) && f.ValueKind == JsonValueKind.Array && f.GetArrayLength() > 0
                        ? (l.GetProperty("tick").GetInt64() + (long)Math.Round((D(f[0], "TargetSeconds") - D(l, "simTimeSec")) / 0.05), D(f[0].GetProperty("Position"), "X"), D(f[0].GetProperty("Position"), "Y")) : null)).ToArray();
                var end = lines.Single(l => l.TryGetProperty("recordType", out _));
                return new(seed, battery, arm, use, ticks, end.GetProperty("terminalStatus").GetString()!, D(end, "missionDurationSec"), D(end, "energyConsumedWh"), D(end, "remainingBatteryWh"),
                    end.GetProperty("decisionTruthReadCount").GetInt64(), end.GetProperty("physicalOutputCount").GetInt64(), end.GetProperty("hydRustCommandCount").GetInt64());
            }
            finally { slots.Release(); }
        }

        // The mission uses about 0.51 Wh and 10 Wh are the reserve. "scarce" cannot finish without the reserve, "enough" just can.
        (string Name, double Wh)[] batteries = [("ample", 25), ("enough", 10.56), ("scarce", 10.30)];
        var results = await Task.WhenAll(new[] { 1337, 7, 42 }.Select(async seed =>
        {
            var learned = await RunRealLearningArmsForFamilyAsync(bin, dll, profiles, hydRust, boat, "Mavera_USV", "HeadingHold", 0, 30, 0, "GoToPoint", 15, 12, 0, null, seed,
                maxAllowedPosRmseM: 1.0, maxAllowedHeadingRmseDeg: 15.0);
            var arms = new[] { ("Fixed", learned.NominalModel), ("Passive", learned.PassiveModel), ("Active", learned.ActiveModel) };
            foreach (var (name, m) in arms)
                _output.WriteLine($"seed {seed} {name}: mass {m.MassKg:F2}, Izz {m.Inertia.Z:F2}, surge drag {m.LinearDragBody.X:F2}, yaw drag {m.AngularLinearDragBody.Z:F2} (real 23.10, 3.26, 9.92, 5.10); learning cost {(name == "Active" ? learned.ActiveLearningCostWh : 0):F4} Wh");
            return await Task.WhenAll(batteries.SelectMany(b => arms.SelectMany(a => new[] { "Shadow", "Advisory", "Integrated" }
                .Select(use => Sail(seed, b.Name, b.Wh, a.Item1, BuildTwinOverride(boat, a.Item2, a.Item1), use))).Prepend(Sail(seed, b.Name, b.Wh, "-", null, "Off"))));
        }));

        var csv = new List<string> { "seed,battery,arm,use,status,seconds,energyWh,remainingWh,distanceLeftM,forecastPosRmseM,forecastEnergyRatio,firstDecision,firstCommand,firstHydRustOutput,firstState,classes" };
        var all = results.SelectMany(r => r).ToArray();
        foreach (var run in all.OrderBy(r => r.Battery).ThenBy(r => r.Arm).ThenBy(r => r.Use).ThenBy(r => r.Seed))
        {
            var off = all.Single(r => r.Use == "Off" && r.Seed == run.Seed && r.Battery == run.Battery);
            var (error, ratio) = Forecast(run);
            var nominal = run.Use == "Off" ? (double.NaN, double.NaN) : Forecast(all.Single(r => r.Arm == "Fixed" && r.Use == run.Use && r.Seed == run.Seed && r.Battery == run.Battery));
            // First tick at which each link of the chain differs from the run without a twin.
            long? First(Func<Tick, Tick, bool> differs) => run.Ticks.Zip(off.Ticks).Where(p => differs(p.First, p.Second)).Select(p => (long?)p.First.N).FirstOrDefault();
            static bool Apart(double[] a, double[] b) => a.Zip(b).Any(p => Math.Abs(p.First - p.Second) > 1e-9);
            var (decision, command, output, state) = (First((a, b) => a.Decision != b.Decision), First((a, b) => Apart(a.Command, b.Command)), First((a, b) => Apart(a.Achieved, b.Achieved)), First((a, b) => Apart(a.State, b.State)));
            bool done = run.Status == "MissionCompleted", offDone = off.Status == "MissionCompleted";
            var classes = new List<string>();
            if (error < nominal.Item1 * 0.9) classes.Add("Prediction improved");
            if (decision is not null) classes.Add("Decision changed");
            if (done && (!offDone || run.Seconds < off.Seconds * 0.99)) classes.Add("Mission improved");
            if (offDone && (!done || run.Seconds > off.Seconds * 1.01)) classes.Add("Mission degraded");
            // Neither arrived: the one that stopped further away did worse.
            if (!done && !offDone && Left(run) > Left(off) + 0.25) classes.Add("Mission degraded");
            if (!done && !offDone && Left(run) < Left(off) - 0.25) classes.Add("Mission improved");
            if (done && offDone && run.EnergyWh < off.EnergyWh * 0.99) classes.Add("Energy improved");
            if (classes.Count == 0) classes.Add(run.Use == "Off" ? "Reference" : "Inconclusive");
            csv.Add(string.Create(CultureInfo.InvariantCulture, $"{run.Seed},{run.Battery},{run.Arm},{run.Use},{run.Status},{run.Seconds:F2},{run.EnergyWh:F4},{run.RemainingWh:F4},{Left(run):F2},{error:F3},{ratio:F3},{decision},{command},{output},{state},{string.Join(" + ", classes)}"));

            Assert.True(run.HydRustCommands > 0 && run.PhysicalOutputs == 0 && run.TruthReads == 0);
            // A shadow only watches: the vehicle must do exactly the same as without it.
            if (run.Use == "Shadow") Assert.Equal((null, null, null, null), (decision, command, output, state));
            // An effect must not come before its cause.
            if (output is not null) Assert.True(command <= output && output <= state);
        }
        string path = Environment.GetEnvironmentVariable("HYDRONOM_TWIN_EXPERIMENT_OUTPUT")!;
        await File.WriteAllLinesAsync(path, csv);
        _output.WriteLine(string.Join('\n', csv));

        static double Left(TwinRun run) => Math.Sqrt(Math.Pow(15 - run.Ticks[^1].State[0], 2) + Math.Pow(12 - run.Ticks[^1].State[1], 2));

        // A forecast says what happens when the plan is followed. Once the reserve stopped the boat, reality no longer tests it.
        static (double PositionRmseM, double EnergyRatio) Forecast(TwinRun run)
        {
            var at = run.Ticks.ToDictionary(t => t.N);
            var before = new Dictionary<long, double>();
            double sum = 0;
            foreach (var t in run.Ticks) { before[t.N] = sum; sum += t.StepWh; }
            long held = run.Ticks.Where(t => t.Decision.EndsWith("SIL_ENERGY_RESERVE")).Select(t => t.N).DefaultIfEmpty(long.MaxValue).First();
            var ended = run.Ticks.Where(t => t.Forecast is { } f && f.Tick < held && at.ContainsKey(f.Tick)).ToArray();
            if (ended.Length == 0) return (double.NaN, double.NaN);
            return (Math.Sqrt(ended.Average(t => Math.Pow(t.Forecast!.Value.X - at[t.Forecast.Value.Tick].State[0], 2) + Math.Pow(t.Forecast.Value.Y - at[t.Forecast.Value.Tick].State[1], 2))),
                ended.Sum(t => t.PredictedWh) / ended.Sum(t => before[t.Forecast!.Value.Tick] - before[t.N]));
        }
    }
}
