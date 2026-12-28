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

/// <summary>Read-only comparison of a recorded experiment campaign.</summary>
public sealed class ExperimentsViewModel : ObservableObject
{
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

    public void Refresh()
    {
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
