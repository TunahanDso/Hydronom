using System.Globalization;

namespace Hydronom.Studio.Client.Experiments;

public sealed record CampaignCell(int Seed, string Family, string LearningArm, string TwinMode, bool Passed, bool InvariantsOk, bool MissionCompleted,
    double MissionProgress, double DistanceTravelledM, double PositionRmseM, double YawRmseDeg, double PredictionAccuracy, double EnergyWh,
    double LearningCostWh, int HoldTicks)
{
    /// <summary>The vehicle did not move. Its small position error says nothing about tracking.</summary>
    public bool Stationary => DistanceTravelledM <= 0;
}

/// <summary>Threshold passes and completed missions are separate facts and are never combined into one rate.</summary>
public sealed record CampaignGroup(string Family, string LearningArm, string TwinMode, int Cells, int Passed, int Completed, int Stationary, double MeanProgress,
    double MeanDistanceM, double MeanPositionRmseM, double MeanYawRmseDeg, double MeanEnergyWh);

public sealed class ExperimentCampaign
{
    public const long MaxBytes = 32 * 1024 * 1024;
    public const string All = "*";

    private ExperimentCampaign(string file, IReadOnlyList<CampaignCell> cells) { File = file; Cells = cells; }

    public string File { get; }
    public IReadOnlyList<CampaignCell> Cells { get; }

    /// <summary>Reads campaign cells from CSV. Every row must contain every used column.</summary>
    public static ExperimentCampaign Load(string file)
    {
        if (new FileInfo(file).Length > MaxBytes) throw new InvalidDataException("Campaign file is too large");
        using var reader = new StreamReader(file);
        string[] header = (reader.ReadLine() ?? throw new InvalidDataException("Campaign file is empty")).Split(',');
        int Column(string name) => Array.IndexOf(header, name) is >= 0 and var i ? i : throw new InvalidDataException($"Campaign column '{name}' is missing");
        int seed = Column("seed"), family = Column("family"), arm = Column("learning_arm"), mode = Column("adt_mode"), passed = Column("passed"),
            invariants = Column("invariants_ok"), completed = Column("mission_completed"), progress = Column("mission_progress_ratio"),
            distance = Column("distance_traveled_m"), position = Column("pos_rmse_m"), yaw = Column("yaw_rmse_deg"), accuracy = Column("pred_accuracy"),
            energy = Column("energy_wh"), learning = Column("learning_cost_wh"), hold = Column("hold_position_ticks");
        var cells = new List<CampaignCell>();
        for (int line = 2; reader.ReadLine() is { } text; line++)
        {
            if (text.Length == 0) continue;
            string[] f = text.Split(',');
            if (f.Length != header.Length) throw new InvalidDataException($"Campaign line {line} has {f.Length} of {header.Length} columns");
            double Number(int i) => double.TryParse(f[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v)
                ? v : throw new InvalidDataException($"Campaign line {line}: '{header[i]}' is not a number");
            bool Flag(int i) => bool.TryParse(f[i], out bool v) ? v : throw new InvalidDataException($"Campaign line {line}: '{header[i]}' is not true or false");
            cells.Add(new((int)Number(seed), f[family], f[arm], f[mode], Flag(passed), Flag(invariants), Flag(completed), Number(progress), Number(distance),
                Number(position), Number(yaw), Number(accuracy), Number(energy), Number(learning), (int)Number(hold)));
        }
        return cells.Count > 0 ? new(Path.GetFullPath(file), cells) : throw new InvalidDataException("Campaign has no cells");
    }

    public IReadOnlyList<CampaignCell> Filter(string family, string arm, string mode) => Cells.Where(c =>
        (family == All || c.Family == family) && (arm == All || c.LearningArm == arm) && (mode == All || c.TwinMode == mode)).ToArray();

    public static IReadOnlyList<CampaignGroup> Group(IEnumerable<CampaignCell> cells) => cells
        .GroupBy(c => (c.Family, c.LearningArm, c.TwinMode))
        .Select(g => new CampaignGroup(g.Key.Family, g.Key.LearningArm, g.Key.TwinMode, g.Count(), g.Count(c => c.Passed), g.Count(c => c.MissionCompleted),
            g.Count(c => c.Stationary), g.Average(c => c.MissionProgress), g.Average(c => c.DistanceTravelledM), g.Average(c => c.PositionRmseM),
            g.Average(c => c.YawRmseDeg), g.Average(c => c.EnergyWh)))
        .ToArray();

    /// <summary>Finds the recorded campaign when Studio runs from a source checkout.</summary>
    public static string? FindInCheckout(string baseDirectory)
    {
        for (var d = new DirectoryInfo(baseDirectory); d != null; d = d.Parent)
        {
            string file = Path.Combine(d.FullName, "docs", "architecture", "roadmap-v2", "evidence", "ac20_450run_campaign", "ac20_campaign_cells.csv");
            if (System.IO.File.Exists(file)) return file;
        }
        return null;
    }
}
