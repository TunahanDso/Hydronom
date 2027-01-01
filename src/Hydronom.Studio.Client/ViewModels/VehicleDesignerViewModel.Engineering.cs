using Hydronom.Studio.Client.Vehicles;

namespace Hydronom.Studio.Client.ViewModels;

/// <summary>Minimal partial hook attaching the P14A Vehicle Engineering workspace to VehicleDesignerViewModel.</summary>
public sealed partial class VehicleDesignerViewModel
{
    private VehicleEngineeringWorkspaceViewModel? _engineering;

    public VehicleEngineeringWorkspaceViewModel Engineering => _engineering ??= new VehicleEngineeringWorkspaceViewModel(
        _userRoot,
        _taken,
        _guard,
        doc =>
        {
            Load(doc);
            Saved?.Invoke(doc.ProfileId);
        },
        (id, root, ct) => InspectProfile is { } inspect
            ? inspect(id, root, ct)
            : Task.FromResult(new Hydronom.Contracts.SilProfileReportV2(2, id, false, ["Runtime validator not connected"], [], [])));
}
