using System.Collections.ObjectModel;
using Hydronom.Studio.Client.Experiments;
using Hydronom.Studio.Client.Localization;

namespace Hydronom.Studio.Client.ViewModels;

public sealed record CampaignGroupRow(CampaignGroup Group)
{
    public string Passed => $"{Group.Passed} / {Group.Cells}";
    public string Completed => $"{Group.Completed} / {Group.Cells}";
    public string Progress => Show.N(Group.MeanProgress * 100, "0.0") + " %";
    public string Distance => Show.N(Group.MeanDistanceM);
    public string PositionRmse => Show.N(Group.MeanPositionRmseM, "0.000");
    public string YawRmse => Show.N(Group.MeanYawRmseDeg);
    public string Energy => Show.N(Group.MeanEnergyWh, "0.0000");
    public string Stationary => Group.Stationary.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public bool HasStationary => Group.Stationary > 0;
    public bool HasFailures => Group.Passed < Group.Cells;
}

public sealed record LabRow(LabComparison Source)
{
    public string Pairs => Source.Pairs.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public string Baseline => Value(Source.Baseline);
    public string Candidate => Value(Source.Candidate);
    public string Difference => Value(Source.Difference);
    public string Interval => Source.Low is null || Source.High is null ? "—" : $"{Value(Source.Low)} … {Value(Source.High)}";
    public string AdjustedP => Value(Source.AdjustedP);
    public bool IsDegraded => Source.Status == "DEGRADED";
    public bool IsImproved => Source.Status == "IMPROVED";
    private static string Value(double? v) => v is { } x ? x.ToString("G4", System.Globalization.CultureInfo.InvariantCulture) : "—";
}

/// <summary>Read-only view of a recorded experiment campaign and of a report of the Intelligence Lab.</summary>
public sealed class ExperimentsViewModel : ObservableObject
{
    public const int ComparisonPage = 2;
    private ExperimentCampaign? _campaign;
    private string _family = ExperimentCampaign.All, _arm = ExperimentCampaign.All, _mode = ExperimentCampaign.All;

    public ObservableCollection<CampaignGroupRow> Groups { get; } = [];
    public IReadOnlyList<string> Families { get; private set; } = [ExperimentCampaign.All];
    public IReadOnlyList<string> Arms { get; private set; } = [ExperimentCampaign.All];
    public IReadOnlyList<string> Modes { get; private set; } = [ExperimentCampaign.All];
    public string Family { get => _family; set { if (value != null && Set(ref _family, value)) Refresh(); } }
    public string Arm { get => _arm; set { if (value != null && Set(ref _arm, value)) Refresh(); } }
    public string Mode { get => _mode; set { if (value != null && Set(ref _mode, value)) Refresh(); } }
    public bool HasCampaign => _campaign != null;
    public string Source => _campaign?.File ?? "";
    public string PassedText { get; private set; } = "—";
    public string CompletedText { get; private set; } = "—";
    public string StationaryText { get; private set; } = "—";
    public string Finding { get; private set; } = "";

    public void Open(string file)
    {
        var campaign = ExperimentCampaign.Load(file);
        _campaign = campaign;
        static string[] Options(IEnumerable<string> values) => [ExperimentCampaign.All, .. values.Distinct().Order(StringComparer.Ordinal)];
        Families = Options(campaign.Cells.Select(c => c.Family));
        Arms = Options(campaign.Cells.Select(c => c.LearningArm));
        Modes = Options(campaign.Cells.Select(c => c.TwinMode));
        _family = _arm = _mode = ExperimentCampaign.All;
        foreach (string name in new[] { nameof(Families), nameof(Arms), nameof(Modes), nameof(Family), nameof(Arm), nameof(Mode), nameof(HasCampaign), nameof(Source) }) Raise(name);
        Refresh();
    }

    // ---- Laboratory report -------------------------------------------------------------------------------------
    private LabReport? _report;
    private string _metric = ExperimentCampaign.All, _verdict = ExperimentCampaign.All;
    private int _page;

    public int Page { get => _page; set => Set(ref _page, value); }
    public ObservableCollection<LabRow> LabRows { get; } = [];
    public IReadOnlyList<string> Metrics { get; private set; } = [ExperimentCampaign.All];
    public IReadOnlyList<string> Verdicts { get; private set; } = [ExperimentCampaign.All];
    public string Metric { get => _metric; set { if (value != null && Set(ref _metric, value)) RefreshReport(); } }
    public string Verdict { get => _verdict; set { if (value != null && Set(ref _verdict, value)) RefreshReport(); } }
    public bool HasReport => _report != null;
    public string ReportSource => _report?.File ?? "";
    public string ReportSummary => _report is { } r ? Localizer.Instance.Format("lab.summary", r.Label, r.Schema, r.Axis, r.Reference, r.Candidate, r.Valid, r.Runs, r.Issues) : "";
    public string ReportCounts => _report is { } r ? Localizer.Instance.Format("lab.counts", r.Passed, r.Assessed, r.Completed, r.Missions) : "";

    public void OpenReport(string file)
    {
        var report = LabReport.Load(file);
        _report = report;
        Metrics = [ExperimentCampaign.All, .. report.Comparisons.Select(c => c.Metric).Distinct().Order(StringComparer.Ordinal)];
        Verdicts = [ExperimentCampaign.All, .. report.Comparisons.Select(c => c.Status).Distinct().Order(StringComparer.Ordinal)];
        _metric = _verdict = ExperimentCampaign.All;
        Page = 1;
        foreach (string name in new[] { nameof(Metrics), nameof(Verdicts), nameof(Metric), nameof(Verdict), nameof(HasReport), nameof(ReportSource) }) Raise(name);
        RefreshReport();
    }

    private void RefreshReport()
    {
        LabRows.Clear();
        foreach (var c in _report?.Comparisons ?? [])
            if ((Metric == ExperimentCampaign.All || c.Metric == Metric) && (Verdict == ExperimentCampaign.All || c.Status == Verdict)) LabRows.Add(new(c));
        Raise(nameof(ReportSummary)); Raise(nameof(ReportCounts));
    }

    public void Refresh()
    {
        RefreshReport();
        if (_campaign is null) return;
        var cells = _campaign.Filter(Family, Arm, Mode);
        int completed = cells.Count(c => c.MissionCompleted), stationary = cells.Count(c => c.Stationary);
        PassedText = $"{cells.Count(c => c.Passed)} / {cells.Count}";
        CompletedText = $"{completed} / {cells.Count}";
        StationaryText = $"{stationary} / {cells.Count}";
        var text = Localizer.Instance;
        double furthest = cells.Count > 0 ? cells.Max(c => c.MissionProgress) * 100 : 0;
        Finding = (completed == 0 && cells.Count > 0 ? text.Format("exp.noneCompleted", furthest) : "")
            + (stationary > 0 ? " " + text.Format("exp.stationaryNote", stationary) : "");
        Groups.Clear();
        foreach (var g in ExperimentCampaign.Group(cells)) Groups.Add(new CampaignGroupRow(g));
        foreach (string name in new[] { nameof(PassedText), nameof(CompletedText), nameof(StationaryText), nameof(Finding) }) Raise(name);
    }
}
