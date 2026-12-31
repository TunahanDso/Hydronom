using System.Globalization;
using System.Text;

namespace Hydronom.Discovery;

/// <summary>
/// CLI compatible with Hydronom Runtime flag style (<c>--sil-session</c>) and verb aliases.
/// </summary>
public static class CliApp
{
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        try
        {
            if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
            {
                stdout.Write(HelpText());
                return 0;
            }

            var parsed = CliArguments.Parse(args);
            var session = new DiscoverySession();
            if (Directory.Exists(parsed.StateDir) && File.Exists(Path.Combine(parsed.StateDir, "session.json")) &&
                parsed.Command is not CliCommand.DiscoverSimulated)
            {
                session.Load(parsed.StateDir);
            }

            switch (parsed.Command)
            {
                case CliCommand.DiscoverSimulated:
                    session.DiscoverSimulated(parsed.Scenario, parsed.Seed);
                    session.Save(parsed.StateDir);
                    stdout.WriteLine($"discovered scenario={parsed.Scenario} seed={parsed.Seed} devices={session.State.Inventory.Count}");
                    return 0;
                case CliCommand.ListInventory:
                    foreach (var item in session.State.Inventory)
                    {
                        stdout.WriteLine(string.Join('\t',
                            item.InventoryKey,
                            item.DeviceIdentity ?? "null",
                            item.DeviceType ?? "null",
                            item.Transport,
                            item.IdentityStatus,
                            FormatNullable(item.SamplingRateHz),
                            item.CalibrationStatus ?? "null"));
                    }
                    return 0;
                case CliCommand.ShowCapabilities:
                    foreach (var item in session.State.Inventory.Where(i => parsed.Device is null || i.InventoryKey == parsed.Device || i.DeviceIdentity == parsed.Device))
                    {
                        stdout.WriteLine($"{item.InventoryKey}: capabilities=[{string.Join(',', item.SupportedCapabilities)}] units=[{string.Join(',', item.MeasurementUnits)}] rateHz={FormatNullable(item.SamplingRateHz)}");
                    }
                    return 0;
                case CliCommand.RunCalibration:
                    var produced = session.RunCalibration(parsed.Seed, parsed.Device);
                    session.Save(parsed.StateDir);
                    stdout.WriteLine($"calibration candidates={produced.Count} seed={parsed.Seed}");
                    return 0;
                case CliCommand.EvaluateCalibration:
                    var evaluated = session.EvaluateCandidates(activateValidated: parsed.Activate);
                    session.Save(parsed.StateDir);
                    stdout.WriteLine($"evaluated={evaluated.Count} validated={evaluated.Count(e => e.State is CalibrationRecordState.Validated or CalibrationRecordState.Active)} rejected={evaluated.Count(e => e.State == CalibrationRecordState.Rejected)} activateOptIn={parsed.Activate}");
                    return 0;
                case CliCommand.ActivateCalibration:
                    if (parsed.Device is null || parsed.Kind is null)
                    {
                        stderr.WriteLine("activate requires --device and --kind");
                        return 2;
                    }
                    var validated = session.State.CalibrationHistory.LastOrDefault(r =>
                        r.InventoryKey == parsed.Device && r.Kind == parsed.Kind && r.State == CalibrationRecordState.Validated);
                    if (validated is null)
                    {
                        stderr.WriteLine("NO_VALIDATED_CALIBRATION");
                        return 1;
                    }
                    var activated = session.Activate(validated.RecordId);
                    session.Save(parsed.StateDir);
                    stdout.WriteLine($"activated {activated.RecordId} state={activated.State}");
                    return 0;
                case CliCommand.ShowCalibrationHistory:
                    foreach (var record in session.State.CalibrationHistory)
                    {
                        stdout.WriteLine($"{record.RecordId}\t{record.Kind}\t{record.State}\t{record.DeviceIdentity}\t{record.Reason}");
                    }
                    return 0;
                case CliCommand.RollbackCalibration:
                    if (parsed.Device is null || parsed.Kind is null)
                    {
                        stderr.WriteLine("rollback requires --device and --kind");
                        return 2;
                    }
                    var restored = session.Rollback(parsed.Device, parsed.Kind.Value);
                    session.Save(parsed.StateDir);
                    stdout.WriteLine($"restored {restored.RecordId} state={restored.State}");
                    return 0;
                case CliCommand.ExportJson:
                    string json = session.ExportJson();
                    if (parsed.OutPath is not null)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(parsed.OutPath)) ?? ".");
                        File.WriteAllText(parsed.OutPath, json);
                        stdout.WriteLine($"wrote {parsed.OutPath}");
                    }
                    else
                    {
                        stdout.WriteLine(json);
                    }
                    return 0;
                default:
                    stderr.WriteLine("unknown command");
                    return 2;
            }
        }
        catch (Exception ex)
        {
            stderr.WriteLine(ex.Message);
            return 1;
        }
    }

    public static string HelpText()
    {
        var sb = new StringBuilder();
        sb.AppendLine("hydronom-discovery — ARGUS self-discovery and calibration (virtual devices only)");
        sb.AppendLine("Runtime-compatible flags:");
        sb.AppendLine("  --discover-simulated [--scenario default] [--seed N] [--state-dir DIR]");
        sb.AppendLine("  --list-inventory");
        sb.AppendLine("  --show-capabilities [--device KEY]");
        sb.AppendLine("  --run-calibration [--seed N] [--device KEY]");
        sb.AppendLine("  --evaluate-calibration [--activate]");
        sb.AppendLine("  --activate-calibration --device KEY --kind ImuBias");
        sb.AppendLine("  --show-calibration-history");
        sb.AppendLine("  --rollback-calibration --device KEY --kind ImuBias");
        sb.AppendLine("  --export-json [--out PATH]");
        sb.AppendLine("Evaluation leaves records Validated. Activation is operator opt-in.");
        sb.AppendLine("Verb aliases: discover, inventory, capabilities, calibrate, evaluate, activate, history, rollback, export");
        return sb.ToString();
    }

    private static string FormatNullable(double? value) =>
        value is null ? "null" : value.Value.ToString("G", CultureInfo.InvariantCulture);
}

internal enum CliCommand
{
    DiscoverSimulated,
    ListInventory,
    ShowCapabilities,
    RunCalibration,
    EvaluateCalibration,
    ShowCalibrationHistory,
    ActivateCalibration,
    RollbackCalibration,
    ExportJson
}

internal sealed class CliArguments
{
    public required CliCommand Command { get; init; }
    public string Scenario { get; init; } = "default";
    public int Seed { get; init; } = DiscoverySession.DefaultSeed;
    public string StateDir { get; init; } = ".hydronom-discovery-state";
    public string? Device { get; init; }
    public CalibrationKind? Kind { get; init; }
    public string? OutPath { get; init; }
    public bool Activate { get; init; }

    public static CliArguments Parse(string[] args)
    {
        string head = args[0];
        CliCommand command = head switch
        {
            "--discover-simulated" or "discover" => CliCommand.DiscoverSimulated,
            "--list-inventory" or "inventory" => CliCommand.ListInventory,
            "--show-capabilities" or "capabilities" => CliCommand.ShowCapabilities,
            "--run-calibration" or "calibrate" => CliCommand.RunCalibration,
            "--evaluate-calibration" or "evaluate" => CliCommand.EvaluateCalibration,
            "--activate-calibration" or "activate" => CliCommand.ActivateCalibration,
            "--show-calibration-history" or "history" => CliCommand.ShowCalibrationHistory,
            "--rollback-calibration" or "rollback" => CliCommand.RollbackCalibration,
            "--export-json" or "export" => CliCommand.ExportJson,
            _ => throw new InvalidOperationException($"UNKNOWN_COMMAND:{head}")
        };

        string scenario = "default";
        int seed = DiscoverySession.DefaultSeed;
        string stateDir = ".hydronom-discovery-state";
        string? device = null;
        CalibrationKind? kind = null;
        string? outPath = null;
        bool activate = false;

        for (int i = 1; i < args.Length; i++)
        {
            string a = args[i];
            string Next() => i + 1 < args.Length ? args[++i] : throw new InvalidOperationException($"MISSING_VALUE:{a}");
            switch (a)
            {
                case "--scenario": scenario = Next(); break;
                case "--seed": seed = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--state-dir": stateDir = Next(); break;
                case "--device": device = Next(); break;
                case "--kind": kind = Enum.Parse<CalibrationKind>(Next(), ignoreCase: true); break;
                case "--out": outPath = Next(); break;
                case "--activate": activate = true; break;
                default: throw new InvalidOperationException($"UNKNOWN_OPTION:{a}");
            }
        }

        return new CliArguments
        {
            Command = command,
            Scenario = scenario,
            Seed = seed,
            StateDir = stateDir,
            Device = device,
            Kind = kind,
            OutPath = outPath,
            Activate = activate
        };
    }
}
