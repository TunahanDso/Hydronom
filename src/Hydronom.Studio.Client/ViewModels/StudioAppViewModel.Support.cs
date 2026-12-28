using System.Collections.ObjectModel;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Projects;
using Hydronom.Studio.Client.Simulation;
using Hydronom.Studio.Client.Vehicles;

namespace Hydronom.Studio.Client.ViewModels;

/// <summary>What the Runtime says about the selected vehicle: package validity and the legs its mission gate can authorize.</summary>
public sealed partial class StudioAppViewModel
{
    private CancellationTokenSource? _inspection;
    private SilProfileReportV2? _report;

    /// <summary>Replaceable for tests. Null when no Runtime is present.</summary>
    public Func<string, string?, CancellationToken, Task<SilProfileReportV2>>? InspectProfile { get => Designer.InspectProfile; set => Designer.InspectProfile = value; }

    public ObservableCollection<LegSupportRow> LegSupport { get; } = [];
    public bool HasLegSupport => LegSupport.Count > 0;

    /// <summary>The mission can start, but the Runtime will not authorize every leg for this vehicle.</summary>
    public string MissionWarning
    {
        get
        {
            if (_project is null || _report is null || _report.ProfileId != _project.ProfileId) return "";
            if (!_report.Valid) return Text.Format("support.invalid", _report.Errors.FirstOrDefault() ?? "");
            var refused = _project.Waypoints.Select(w => w.Kind).Distinct().Where(k => _report.Legs.Any(l => l.Kind == k && !l.Supported)).ToArray();
            if (refused.Length > 0) return Text.Format("support.refused", string.Join(", ", refused.Select(k => Text["leg." + k])));
            bool needsHeight = _project.Waypoints.Any(w => w.Kind == SilLegKindV2.Waypoint && w.Z != 0);
            return needsHeight && _report.Legs.Any(l => l is { Kind: SilLegKindV2.Waypoint, Reason: "XY_ONLY" }) ? Text["support.planarOnly"] : "";
        }
    }

    public bool HasMissionWarning => MissionWarning.Length > 0;

    private static StudioProject StarterFor(VehicleProfileSummary v) => StudioProject.StarterFor(v.ProfileId, v.DisplayName, v.Domain, v.HasSail);

    private async Task InspectVehicleAsync(VehicleProfileSummary vehicle)
    {
        _inspection?.Cancel();
        var current = _inspection = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        _report = null;
        RebuildSupport();
        if (InspectProfile is not { } inspect) return;
        try
        {
            var report = await inspect(vehicle.ProfileId, vehicle.ProfilesRoot, current.Token).ConfigureAwait(false);
            _post(() =>
            {
                if (current.IsCancellationRequested || _vehicle?.ProfileId != report.ProfileId) return;
                _report = report;
                RebuildSupport();
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or System.ComponentModel.Win32Exception)
        {
            _post(() => LogText(LogLevel.Warning, e.Message));
        }
    }

    private void RebuildSupport()
    {
        LegSupport.Clear();
        foreach (var leg in _report?.Legs ?? []) LegSupport.Add(new LegSupportRow(leg));
        Raise(nameof(HasLegSupport)); Raise(nameof(MissionWarning)); Raise(nameof(HasMissionWarning));
    }
}
