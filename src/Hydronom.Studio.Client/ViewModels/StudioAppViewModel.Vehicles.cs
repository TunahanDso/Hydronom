using Hydronom.Studio.Client.Projects;
using Hydronom.Studio.Client.Vehicles;
using Hydronom.Studio.Client.Visualization;

namespace Hydronom.Studio.Client.ViewModels;

/// <summary>Vehicle catalog, the designer, and what the simulation viewport lets the operator pick and move.</summary>
public sealed partial class StudioAppViewModel
{
    public VehicleDesignerViewModel Designer { get; }
    /// <summary>The document has its own property panel and shows no run data.</summary>
    public bool HidesInspector => InDesigner || _document is StudioDocument.Twin or StudioDocument.Fleet;
    public bool HidesRunData => InDesigner || InFleet;
    /// <summary>The operation has its own panels and commands.</summary>
    public bool InFleet => _document == StudioDocument.Fleet;
    private string? _designerFollowed;
    private bool InDesigner => _document == StudioDocument.Vehicle;

    private VehicleDesignerViewModel CreateDesigner()
    {
        var designer = new VehicleDesignerViewModel(Paths.Vehicles, id => Catalog.Any(c => c.Profile?.ProfileId == id || Path.GetFileName(c.Directory) == id), _post, Guard, Log)
        {
            InspectMesh = MeshReport.Inspect
        };
        designer.Saved += OnPackageSaved;
        designer.UseRequested += id => { if (Vehicles.FirstOrDefault(v => v.ProfileId == id) is { } v) UseVehicle(v); };
        designer.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(VehicleDesignerViewModel.Title)) return;
            Raise(nameof(DesignerVehicle));
            if (InDesigner) RefreshCommands();
        };
        return designer;
    }

    /// <summary>The package shown in the designer. Unsaved changes keep it open.</summary>
    public VehicleProfileSummary? DesignerVehicle
    {
        get => Vehicles.FirstOrDefault(v => v.ProfileId == Designer.Package?.ProfileId);
        set
        {
            if (value is null || value.ProfileId == Designer.Package?.ProfileId) return;
            if (Designer.Package is { IsDirty: true }) { Log(LogLevel.Warning, "design.unsaved", Designer.Package.DisplayName); Raise(); return; }
            Guard(() => Designer.Open(value));
        }
    }

    private void OnDocumentChanged()
    {
        if (_document == StudioDocument.Twin) Twin.Refresh();
        if (InFleet && Fleet.Scene is null) _ = Fleet.PreviewAsync(); // The map is there before anything runs.
        // The designer follows the project's vehicle, but it keeps a package that the operator edits or chose there.
        if (InDesigner && Designer.Package is not { IsReadOnly: false } && (_vehicle ?? Vehicles.FirstOrDefault()) is { } v && (Designer.Package is null || v.ProfileId != _designerFollowed))
        {
            _designerFollowed = v.ProfileId;
            Guard(() => Designer.Open(v));
        }
        RefreshCommands();
    }

    /// <summary>Uses a vehicle in the open project, or starts a project for it.</summary>
    public void UseVehicle(VehicleProfileSummary vehicle)
    {
        if (_controller.IsActive) { Log(LogLevel.Warning, "log.stopFirst"); return; }
        if (_project is null) OpenProject(StarterFor(vehicle), null);
        else SelectedVehicle = vehicle;
        Document = StudioDocument.Simulation;
    }

    public void OpenVehicle(VehicleProfileSummary vehicle) => OpenProject(StarterFor(vehicle), null);

    private void LoadCatalog(string root)
    {
        Guard(() => Add(VehicleProfileCatalog.Scan(root)));
        LoadUserPackages();
    }

    private void LoadUserPackages()
    {
        foreach (var old in Catalog.Where(c => Path.GetDirectoryName(c.Directory) == Path.GetFullPath(Paths.Vehicles)).ToArray()) Catalog.Remove(old);
        if (Directory.Exists(Paths.Vehicles)) Guard(() => Add(VehicleProfileCatalog.Scan(Path.GetFullPath(Paths.Vehicles), userPackages: true)));
        Raise(nameof(Vehicles));
    }

    private void Add(IEnumerable<VehicleCatalogEntry> entries)
    {
        foreach (var found in entries)
        {
            // Two packages with one ID would make the choice of the Runtime unclear.
            var entry = found.Profile is { } p && Vehicles.Any(v => v.ProfileId == p.ProfileId) ? found with { Profile = null, Error = Text.Format("design.duplicateId", p.ProfileId) } : found;
            Catalog.Add(entry);
            if (entry.Error != null) Log(LogLevel.Error, "log.profileBroken", $"{Path.GetFileName(entry.Directory)}: {entry.Error}");
        }
    }

    private void OnPackageSaved(string id)
    {
        LoadUserPackages();
        if (_vehicle?.IsUserPackage == true && Vehicles.FirstOrDefault(v => v.ProfileId == _vehicle.ProfileId) is { } next)
        {
            _vehicle = next;
            if (id == next.ProfileId)
            {
                ShowDesign(); // A finished run was made with the package before this change.
                _device = null;
                _treeShape = "";
                BuildTree();
                RebuildInspector();
                Charts = TelemetryChartModel.For(next);
                if (!_controller.IsActive) _ = InspectVehicleAsync(next);
            }
        }
        Raise(nameof(SelectedVehicle)); Raise(nameof(DesignerVehicle));
    }

    // ---- Simulation viewport ---------------------------------------------------------------------------------
    public ViewportAtmosphere Atmosphere => _project?.Atmosphere ?? new();
    public byte[]? VehicleModel => _vehicle?.RenderModelUtf8;

    /// <summary>Cameras in the order of their number keys. Below the ground, or in the air, there is nothing to look up from.</summary>
    public IReadOnlyList<ViewportCameraKind> Cameras =>
    [
        ViewportCameraKind.Orbit, ViewportCameraKind.Follow, ViewportCameraKind.Free, ViewportCameraKind.Top, ViewportCameraKind.Onboard, ViewportCameraKind.Chase, ViewportCameraKind.Side,
        ViewportCameraKind.Cinematic, .. (_vehicle?.Domain is Contracts.VizSceneDomainV1.GroundTerrain or Contracts.VizSceneDomainV1.AerialSky ? Array.Empty<ViewportCameraKind>() : new[] { ViewportCameraKind.Underwater })
    ];
    public string EmptyText => Text["viewport.noVehicle"];

    public ViewportLayers Layers
    {
        get => (ViewportLayers)Preferences.Layers & ViewportLayers.Selectable;
        set { Preferences = Preferences with { Layers = (uint)(value & ViewportLayers.Selectable) }; Raise(); UpdateLegend(); }
    }

    private IReadOnlyList<LegendRow> _legend = [];
    public IReadOnlyList<LegendRow> Legend => _legend;
    public bool HasLegend => _legend.Count > 0;

    private void UpdateLegend()
    {
        var rows = Document == StudioDocument.Simulation ? SceneLegend.Build(_run, Head.Seconds, Layers) : [];
        if (rows.SequenceEqual(_legend)) return;
        bool had = HasLegend;
        _legend = rows;
        Raise(nameof(Legend));
        if (had != HasLegend) Raise(nameof(HasLegend));
    }
}
