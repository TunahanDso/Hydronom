using System.Collections.ObjectModel;
using System.Globalization;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.Vehicles;
using Hydronom.Studio.Client.VehicleEngineering;

namespace Hydronom.Studio.Client.ViewModels;

public sealed record CatalogDisplayRow(CatalogComponentEntry Entry)
{
    public string CatalogId => Entry.CatalogId;
    public string Label => Localizer.Instance.Language == "tr" ? Entry.NameTr : Entry.NameEn;
    public string Summary => Localizer.Instance.Language == "tr" ? Entry.SummaryTr : Entry.SummaryEn;
    public string CategoryText => Entry.Category.ToString();
    public string ProvenanceText => Entry.DefaultProvenance.ToString();
    public override string ToString() => $"{Label} [{CategoryText}]";
}

public sealed record ComponentListRow(EngineeringComponent Component)
{
    public string Id => Component.Id;
    public string Name => Component.Name;
    public string CategoryText => Component.Category.ToString();
    public string Detail =>
        $"{Component.Category} · {Component.MassKg.Value.ToString("0.###", CultureInfo.InvariantCulture)} kg · ({Component.PositionM.X:0.##}, {Component.PositionM.Y:0.##}, {Component.PositionM.Z:0.##}) m"
        + (Component.IsLocked ? " · LOCKED" : "")
        + (!Component.IsEnabled ? " · OFF" : "");
    public override string ToString() => $"{Name} ({Detail})";
}

public sealed record FindingDisplayRow(EngineeringFinding Finding)
{
    public string SeverityText => Finding.Severity.ToString();
    public string Code => Finding.Code;
    public string CategoryText => Finding.Category.ToString();
    public string ComponentText => Finding.ComponentId ?? "-";
    public string ValueWithUnit => string.IsNullOrWhiteSpace(Finding.Unit) ? Finding.ValueText : $"{Finding.ValueText} {Finding.Unit}";
    public string Message => Localizer.Instance.Language == "tr" ? Finding.MessageTr : Finding.MessageEn;
    public string Recommendation => Localizer.Instance.Language == "tr" ? Finding.RecommendationTr : Finding.RecommendationEn;
    public string Basis => Finding.Basis;
    public bool IsError => Finding.Severity == DiagnosticSeverity.Error;
    public bool IsWarning => Finding.Severity == DiagnosticSeverity.Warning;
}

public sealed record EngineeringMetricDisplayRow(string Label, string Value, string Unit, string Provenance);

/// <summary>
/// UI-facing ViewModel for P14A Vehicle Engineering & Virtual Prototyping.
/// Drives blank vehicle creation, catalog snapshots, numeric/2D-canvas editing (TR comma and EN dot decimals),
/// live SI engineering analysis, Runtime validation state tracking, and A/B comparison.
/// </summary>
public sealed class VehicleEngineeringWorkspaceViewModel : ObservableObject
{
    private readonly string _userPackagesRoot;
    private readonly Func<string, bool> _isProfileIdTaken;
    private readonly Action<Action> _guard;
    private readonly Action<VehiclePackageDocument> _onExportedPackage;
    private readonly Func<string, string?, CancellationToken, Task<SilProfileReportV2>>? _inspectRuntime;
    private readonly Stack<VehicleEngineeringProject> _undo = new();
    private readonly Stack<VehicleEngineeringProject> _redo = new();

    private VehicleEngineeringProject _project;
    private VehicleEngineeringReport _report;
    private VehicleEngineeringProject? _baselineProjectA;
    private string? _baselinePackageDirA;
    private string? _activePackageDir;
    private DesignComparisonReport? _comparison;
    private CatalogDisplayRow? _selectedCatalogItem;
    private ComponentListRow? _selectedComponentRow;
    private string _newName = "Yeni USV 1";
    private VehicleFamily _newFamily = VehicleFamily.SurfaceVessel;
    private string _newLengthText = "1.30";
    private string _newWidthText = "0.72";
    private string _newHeightText = "0.34";
    private string _statusMessage = "";
    private string _cloneVariantName = "Tasarım B (Geniş İtici)";

    // Selected component editable text fields (accept both Turkish ',' and English '.' decimals!)
    private string _compNameText = "", _compMassText = "", _compPosXText = "", _compPosYText = "", _compPosZText = "";
    private string _compRotXText = "", _compRotYText = "", _compRotZText = "", _compPowerText = "", _compThrustFwdText = "", _compThrustRevText = "";
    private bool _syncingFields;

    public VehicleEngineeringWorkspaceViewModel(
        string userPackagesRoot,
        Func<string, bool> isProfileIdTaken,
        Action<Action> guard,
        Action<VehiclePackageDocument> onExportedPackage,
        Func<string, string?, CancellationToken, Task<SilProfileReportV2>>? inspectRuntime = null)
    {
        _userPackagesRoot = userPackagesRoot;
        _isProfileIdTaken = isProfileIdTaken;
        _guard = guard;
        _onExportedPackage = onExportedPackage;
        _inspectRuntime = inspectRuntime;

        Catalog = new VehicleComponentCatalog();
        _project = VehicleProjectWorkflow.CreateBlankProject("YTÜ CORE USV Taslak", VehicleFamily.SurfaceVessel, 1.30, 0.72, 0.34);
        _report = EngineeringMath.Analyze(_project, VehicleProjectWorkflow.ComputeDesignFingerprint(_project));

        CreateBlankCommand = new RelayCommand(() => _guard(CreateBlankFromInputs));
        AddFromCatalogCommand = new RelayCommand(() => _guard(AddSelectedCatalogItem), () => SelectedCatalogItem != null);
        DuplicateComponentCommand = new RelayCommand(() => _guard(DuplicateSelectedComponent), () => SelectedComponent != null);
        MirrorComponentCommand = new RelayCommand(() => _guard(MirrorSelectedComponent), () => SelectedComponent != null);
        ToggleLockComponentCommand = new RelayCommand(() => _guard(ToggleLockSelectedComponent), () => SelectedComponent != null);
        RemoveComponentCommand = new RelayCommand(() => _guard(RemoveSelectedComponent), () => SelectedComponent is { IsLocked: false });
        UndoCommand = new RelayCommand(() => _guard(Undo), () => _undo.Count > 0);
        RedoCommand = new RelayCommand(() => _guard(Redo), () => _redo.Count > 0);
        ExportPackageCommand = new RelayCommand(() => _guard(() => ExportCurrentToPackage()), () => !_report.HasBlockingErrors);
        CaptureBaselineACommand = new RelayCommand(() => _guard(CaptureCurrentAsBaselineA));
        CloneForVariantBCommand = new RelayCommand(() => _guard(CloneCurrentAsVariantB));
        CompareAnalyticalCommand = new RelayCommand(() => _guard(RunAnalyticalComparison), () => _baselineProjectA != null);

        RebuildCatalogRows();
        RebuildUiState();
    }

    private static Localizer L => Localizer.Instance;

    public VehicleComponentCatalog Catalog { get; }
    public VehicleEngineeringProject Project => _project;
    public VehicleEngineeringReport Report => _report;
    public DesignComparisonReport? Comparison => _comparison;
    public VehicleEngineeringProject? BaselineProjectA => _baselineProjectA;
    public string? ActivePackageDirectory => _activePackageDir;

    public event Action? ProjectChanged;

    public IReadOnlyList<VehicleFamily> AvailableFamilies { get; } =
        [VehicleFamily.SurfaceVessel, VehicleFamily.UnderwaterVehicle, VehicleFamily.GroundVehicle, VehicleFamily.AerialVehicle];

    public ObservableCollection<CatalogDisplayRow> CatalogItems { get; } = [];
    public ObservableCollection<ComponentListRow> Components { get; } = [];
    public ObservableCollection<EngineeringMetricDisplayRow> SummaryMetrics { get; } = [];
    public ObservableCollection<FindingDisplayRow> Findings { get; } = [];
    public ObservableCollection<ComparisonMetricRow> ComparisonRows { get; } = [];

    public RelayCommand CreateBlankCommand { get; }
    public RelayCommand AddFromCatalogCommand { get; }
    public RelayCommand DuplicateComponentCommand { get; }
    public RelayCommand MirrorComponentCommand { get; }
    public RelayCommand ToggleLockComponentCommand { get; }
    public RelayCommand RemoveComponentCommand { get; }
    public RelayCommand UndoCommand { get; }
    public RelayCommand RedoCommand { get; }
    public RelayCommand ExportPackageCommand { get; }
    public RelayCommand CaptureBaselineACommand { get; }
    public RelayCommand CloneForVariantBCommand { get; }
    public RelayCommand CompareAnalyticalCommand { get; }

    public string NewBlankName { get => _newName; set => Set(ref _newName, value); }
    public VehicleFamily NewBlankFamily { get => _newFamily; set => Set(ref _newFamily, value); }
    public string NewBlankLengthText { get => _newLengthText; set => Set(ref _newLengthText, value); }
    public string NewBlankWidthText { get => _newWidthText; set => Set(ref _newWidthText, value); }
    public string NewBlankHeightText { get => _newHeightText; set => Set(ref _newHeightText, value); }
    public string CloneVariantName { get => _cloneVariantName; set => Set(ref _cloneVariantName, value); }
    public string StatusMessage { get => _statusMessage; private set => Set(ref _statusMessage, value); }

    public CatalogDisplayRow? SelectedCatalogItem
    {
        get => _selectedCatalogItem;
        set { if (Set(ref _selectedCatalogItem, value)) RefreshCommands(); }
    }

    public ComponentListRow? SelectedComponentRow
    {
        get => _selectedComponentRow;
        set
        {
            if (Set(ref _selectedComponentRow, value))
            {
                SyncSelectedComponentFields();
                RefreshCommands();
                Raise(nameof(HasSelectedComponent));
                Raise(nameof(IsSelectedThruster));
                Raise(nameof(CanEditSelectedComponent));
            }
        }
    }

    public EngineeringComponent? SelectedComponent => _selectedComponentRow?.Component;
    public bool HasSelectedComponent => SelectedComponent != null;
    public bool IsSelectedThruster => SelectedComponent is { Category: ComponentCategory.Thruster, Thruster: not null };
    public bool CanEditSelectedComponent => SelectedComponent is { IsLocked: false };

    public string ProjectHeader => $"{_project.DisplayName} ({_project.ProfileId} · {_project.Family} · {_project.AxisConvention})";
    public string ValidationBadgeText => _project.RuntimeValidationState switch
    {
        ValidationState.Valid when VehicleProjectWorkflow.IsReadyForSil(_project) => L["eng.validation.valid"],
        ValidationState.Invalid => L["eng.validation.invalid"],
        ValidationState.Stale => L["eng.validation.stale"],
        _ => L["eng.validation.notValidated"]
    };
    public bool CanLaunchSil => VehicleProjectWorkflow.IsReadyForSil(_project);
    public string VisualPhysicalNotice => L["eng.visualPhysicalNotice"];
    public string BaselineStatusText => _baselineProjectA is null
        ? L["eng.compare.noBaseline"]
        : L.Format("eng.compare.baselineSet", _baselineProjectA.DisplayName, _baselineProjectA.ProfileId);

    // ---- Selected Component Editable Fields (TR comma ',' and EN dot '.' safe) -------------------------------
    public string CompNameText { get => _compNameText; set { if (Set(ref _compNameText, value) && !_syncingFields) EditSelected(c => c with { Name = value.Trim() }); } }
    public string CompMassText { get => _compMassText; set { if (Set(ref _compMassText, value) && !_syncingFields && TryParseDec(value, out double v)) EditSelected(c => c with { MassKg = c.MassKg with { Value = v, Provenance = ValueProvenance.UserInput } }); } }
    public string CompPosXText { get => _compPosXText; set { if (Set(ref _compPosXText, value) && !_syncingFields && TryParseDec(value, out double v)) EditSelected(c => c with { PositionM = new(v, c.PositionM.Y, c.PositionM.Z) }); } }
    public string CompPosYText { get => _compPosYText; set { if (Set(ref _compPosYText, value) && !_syncingFields && TryParseDec(value, out double v)) EditSelected(c => c with { PositionM = new(c.PositionM.X, v, c.PositionM.Z) }); } }
    public string CompPosZText { get => _compPosZText; set { if (Set(ref _compPosZText, value) && !_syncingFields && TryParseDec(value, out double v)) EditSelected(c => c with { PositionM = new(c.PositionM.X, c.PositionM.Y, v) }); } }
    public string CompRotXText { get => _compRotXText; set { if (Set(ref _compRotXText, value) && !_syncingFields && TryParseDec(value, out double v)) EditSelected(c => c with { RotationDeg = new(v, c.RotationDeg.Y, c.RotationDeg.Z) }); } }
    public string CompRotYText { get => _compRotYText; set { if (Set(ref _compRotYText, value) && !_syncingFields && TryParseDec(value, out double v)) EditSelected(c => c with { RotationDeg = new(c.RotationDeg.X, v, c.RotationDeg.Z) }); } }
    public string CompRotZText { get => _compRotZText; set { if (Set(ref _compRotZText, value) && !_syncingFields && TryParseDec(value, out double v)) EditSelected(c => c with { RotationDeg = new(c.RotationDeg.X, c.RotationDeg.Y, v) }); } }
    public string CompPowerText { get => _compPowerText; set { if (Set(ref _compPowerText, value) && !_syncingFields && TryParseDec(value, out double v)) EditSelected(c => c with { NominalPowerWatts = new TrackedScalar(v, "W", ValueProvenance.UserInput) }); } }
    public string CompThrustFwdText { get => _compThrustFwdText; set { if (Set(ref _compThrustFwdText, value) && !_syncingFields && TryParseDec(value, out double v)) EditSelected(c => c.Thruster is { } t ? c with { Thruster = t with { MaxForwardThrustN = v, SpecProvenance = ValueProvenance.UserInput } } : c); } }
    public string CompThrustRevText { get => _compThrustRevText; set { if (Set(ref _compThrustRevText, value) && !_syncingFields && TryParseDec(value, out double v)) EditSelected(c => c.Thruster is { } t ? c with { Thruster = t with { MaxReverseThrustN = v, SpecProvenance = ValueProvenance.UserInput } } : c); } }

    private static bool TryParseDec(string text, out double value)
    {
        try { value = (double)DecimalText.Parse(text); return double.IsFinite(value); }
        catch (FormatException) { value = 0; return false; }
    }

    // ---- Core Actions ----------------------------------------------------------------------------------------
    public void CreateBlankFromInputs()
    {
        double l = (double)DecimalText.Parse(NewBlankLengthText);
        double w = (double)DecimalText.Parse(NewBlankWidthText);
        double h = (double)DecimalText.Parse(NewBlankHeightText);
        string name = string.IsNullOrWhiteSpace(NewBlankName) ? "Yeni Araç" : NewBlankName.Trim();
        string baseId = VehicleProjectWorkflow.Slug(name);
        string freeId = baseId;
        for (int n = 2; _isProfileIdTaken(freeId) || Directory.Exists(Path.Combine(_userPackagesRoot, freeId)); n++) freeId = $"{baseId}_{n}";
        var blank = VehicleProjectWorkflow.CreateBlankProject(name, NewBlankFamily, l, w, h, customProfileId: freeId);
        LoadProject(blank, packageDirectory: null, clearUndo: true);
        StatusMessage = L.Format("eng.status.blankCreated", blank.DisplayName, blank.ProfileId);
    }

    public void LoadProject(VehicleEngineeringProject project, string? packageDirectory = null, bool clearUndo = true)
    {
        if (clearUndo) { _undo.Clear(); _redo.Clear(); }
        _project = project;
        _activePackageDir = packageDirectory;
        RebuildUiState();
        ProjectChanged?.Invoke();
    }

    public void LoadFromPackageDirectory(string packageDirectory)
    {
        var proj = VehicleProjectWorkflow.LoadFromPackageDirectory(packageDirectory);
        LoadProject(proj, packageDirectory, clearUndo: true);
        StatusMessage = L.Format("eng.status.loadedPackage", proj.DisplayName);
    }

    public void AddComponentFromCatalog(string catalogId, string? customName = null, Vector3SiV1? positionM = null)
    {
        var entry = Catalog.Find(catalogId) ?? throw new InvalidOperationException($"Unknown catalog item '{catalogId}'.");
        string id = VehicleProjectWorkflow.FreeComponentId(_project, entry.Category.ToString());
        string name = customName ?? (L.Language == "tr" ? entry.NameTr : entry.NameEn);
        var inst = Catalog.Instantiate(catalogId, id, name, positionM);
        // Ensure unique thruster channel and bus address when adding multiple instances
        if (inst.Thruster is { } t)
        {
            int count = _project.Components.Count(c => c.Category == ComponentCategory.Thruster) + 1;
            inst = inst with { Thruster = t with { Channel = $"pwm_{count}" }, BusAddress = $"pwm_{count}" };
        }
        else if (!string.IsNullOrWhiteSpace(inst.BusAddress) && _project.Components.Any(c => string.Equals(c.BusAddress, inst.BusAddress, StringComparison.OrdinalIgnoreCase)))
        {
            inst = inst with { BusAddress = $"{inst.BusAddress}_{_project.Components.Count + 1}" };
        }
        ApplyEdit(p => p with { Components = [.. p.Components, inst] }, selectComponentId: inst.Id);
    }

    private void AddSelectedCatalogItem()
    {
        if (SelectedCatalogItem is { } row) AddComponentFromCatalog(row.CatalogId);
    }

    public void DuplicateSelectedComponent()
    {
        if (SelectedComponent is not { } src) return;
        string id = VehicleProjectWorkflow.FreeComponentId(_project, src.Id);
        var copy = src with
        {
            Id = id,
            Name = $"{src.Name} 2",
            IsLocked = false,
            PositionM = new(src.PositionM.X, src.PositionM.Y + 0.05, src.PositionM.Z),
            BusAddress = string.IsNullOrWhiteSpace(src.BusAddress) ? src.BusAddress : $"{src.BusAddress}_2",
            Thruster = src.Thruster is { } t ? t with { Channel = $"{t.Channel}_2" } : null
        };
        ApplyEdit(p => p with { Components = [.. p.Components, copy] }, selectComponentId: copy.Id);
    }

    public void MirrorSelectedComponent()
    {
        if (SelectedComponent is not { } src) return;
        string id = VehicleProjectWorkflow.FreeComponentId(_project, src.Category.ToString());
        int chNum = _project.Components.Count(c => c.Category == ComponentCategory.Thruster) + 1;
        var mirror = VehicleProjectWorkflow.CreateSymmetricMirror(src, id, $"{src.Name} (Mirror)", $"pwm_{chNum}");
        ApplyEdit(p => p with { Components = [.. p.Components, mirror] }, selectComponentId: mirror.Id);
    }

    public void ToggleLockSelectedComponent()
    {
        if (SelectedComponent is not { } src) return;
        ApplyEdit(p => p with { Components = p.Components.Select(c => c.Id == src.Id ? c with { IsLocked = !c.IsLocked } : c).ToArray() }, selectComponentId: src.Id);
    }

    public void RemoveSelectedComponent()
    {
        if (SelectedComponent is not { IsLocked: false } src) return;
        ApplyEdit(p => p with { Components = p.Components.Where(c => c.Id != src.Id).ToArray() }, selectComponentId: null);
    }

    /// <summary>Called directly by the 2D Top/Side blueprint canvas pointer drag. Updates the exact same data model as numeric inputs.</summary>
    public void MoveComponentFromCanvas(string componentId, double x, double y, double z, double snapStepM = 0.01)
    {
        var comp = _project.Components.FirstOrDefault(c => c.Id == componentId);
        if (comp is null || comp.IsLocked) return;
        static double Snap(double v, double step) => step > 0 ? Math.Round(v / step) * step : v;
        var nextPos = new Vector3SiV1(Math.Round(Snap(x, snapStepM), 4), Math.Round(Snap(y, snapStepM), 4), Math.Round(Snap(z, snapStepM), 4));
        if (nextPos == comp.PositionM) return;
        ApplyEdit(p => p with { Components = p.Components.Select(c => c.Id == componentId ? c with { PositionM = nextPos } : c).ToArray() }, selectComponentId: componentId);
    }

    public void SelectComponentById(string? id)
    {
        SelectedComponentRow = id is null ? null : Components.FirstOrDefault(r => r.Id == id);
    }

    public void SaveDraft(string draftFilePath)
    {
        VehicleProjectWorkflow.SaveDraft(_project, draftFilePath);
        StatusMessage = L.Format("eng.status.draftSaved", draftFilePath);
    }

    public void OpenDraft(string draftFilePath)
    {
        var loaded = VehicleProjectWorkflow.LoadDraft(draftFilePath);
        LoadProject(loaded, packageDirectory: null, clearUndo: true);
        StatusMessage = L.Format("eng.status.draftLoaded", loaded.DisplayName);
    }

    public VehiclePackageDocument ExportCurrentToPackage(string? explicitDirectory = null)
    {
        string targetDir = explicitDirectory ?? _activePackageDir ?? Path.Combine(_userPackagesRoot, _project.ProfileId);
        var doc = VehicleProjectWorkflow.ExportToPackage(_project, targetDir, _report);
        _activePackageDir = targetDir;
        _onExportedPackage(doc);
        StatusMessage = L.Format("eng.status.packageExported", targetDir);
        return doc;
    }

    public async Task<SilProfileReportV2?> ValidateWithRuntimeAsync(CancellationToken ct = default)
    {
        if (_inspectRuntime is null)
        {
            StatusMessage = L["eng.validation.noRuntime"];
            return null;
        }
        if (_report.HasBlockingErrors)
        {
            _project = VehicleProjectWorkflow.RecordValidationResult(
                _project, false,
                _report.Findings.Where(f => f.Severity == DiagnosticSeverity.Error).Select(f => $"{f.Code}: {f.MessageEn}").ToArray(),
                [], "StudioEngineeringPrecheck");
            RebuildUiState();
            return null;
        }
        string staging = Path.Combine(Path.GetTempPath(), $"hydronom-p14a-val-{Guid.NewGuid():N}");
        try
        {
            VehicleProjectWorkflow.ExportToPackage(_project, Path.Combine(staging, _project.ProfileId), _report);
            var verdict = await _inspectRuntime(_project.ProfileId, staging, ct).ConfigureAwait(false);
            _project = VehicleProjectWorkflow.RecordValidationResult(_project, verdict.Valid, verdict.Errors, verdict.Warnings, "Hydronom.Runtime");
            RebuildUiState();
            StatusMessage = verdict.Valid ? L["eng.validation.valid"] : L["eng.validation.invalid"];
            return verdict;
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch (IOException) { }
        }
    }

    public void CaptureCurrentAsBaselineA()
    {
        _baselineProjectA = _project;
        _baselinePackageDirA = _activePackageDir;
        Raise(nameof(BaselineStatusText));
        RefreshCommands();
        StatusMessage = L.Format("eng.compare.baselineSet", _project.DisplayName, _project.ProfileId);
    }

    public void CloneCurrentAsVariantB()
    {
        _baselineProjectA = _project;
        _baselinePackageDirA = _activePackageDir;
        string name = string.IsNullOrWhiteSpace(CloneVariantName) ? $"{_project.DisplayName} B" : CloneVariantName.Trim();
        var variantB = VehicleProjectWorkflow.DuplicateProject(_project, name, id => _isProfileIdTaken(id) || Directory.Exists(Path.Combine(_userPackagesRoot, id)));
        LoadProject(variantB, packageDirectory: null, clearUndo: true);
        Raise(nameof(BaselineStatusText));
        StatusMessage = L.Format("eng.compare.variantCreated", variantB.DisplayName, variantB.ProfileId);
    }

    public void RunAnalyticalComparison()
    {
        if (_baselineProjectA is null) return;
        _comparison = DesignComparisonEngine.CompareAnalytical(_baselineProjectA, _project);
        SyncComparisonRows();
        StatusMessage = L.Format("eng.compare.doneAnalytical", _baselineProjectA.DisplayName, _project.DisplayName);
    }

    public async Task<DesignComparisonReport?> RunOfflineSilComparisonAsync(string runtimeDllPath, string? exportReportDirectory = null, CancellationToken ct = default)
    {
        if (_baselineProjectA is null) return null;
        string dirA = _baselinePackageDirA ?? Path.Combine(_userPackagesRoot, _baselineProjectA.ProfileId);
        if (!File.Exists(Path.Combine(dirA, "manifest.json")))
            VehicleProjectWorkflow.ExportToPackage(_baselineProjectA, dirA);
        string dirB = _activePackageDir ?? Path.Combine(_userPackagesRoot, _project.ProfileId);
        if (!File.Exists(Path.Combine(dirB, "manifest.json")))
            VehicleProjectWorkflow.ExportToPackage(_project, dirB);

        _comparison = await DesignComparisonEngine.CompareWithOfflineSilAsync(_baselineProjectA, dirA, _project, dirB, runtimeDllPath, ct: ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(exportReportDirectory))
            DesignComparisonEngine.WriteComparisonArtifacts(_comparison, exportReportDirectory);
        SyncComparisonRows();
        StatusMessage = L.Format("eng.compare.doneSil", _comparison.SilScenarios.Count);
        return _comparison;
    }

    public void Undo()
    {
        if (_undo.Count == 0) return;
        _redo.Push(_project);
        _project = _undo.Pop();
        RebuildUiState();
        ProjectChanged?.Invoke();
    }

    public void Redo()
    {
        if (_redo.Count == 0) return;
        _undo.Push(_project);
        _project = _redo.Pop();
        RebuildUiState();
        ProjectChanged?.Invoke();
    }

    public void Relabel()
    {
        RebuildCatalogRows();
        RebuildUiState();
    }

    // ---- Internal Helpers ------------------------------------------------------------------------------------
    private void EditSelected(Func<EngineeringComponent, EngineeringComponent> transform)
    {
        if (SelectedComponent is not { IsLocked: false } src) return;
        var updated = transform(src);
        ApplyEdit(p => p with { Components = p.Components.Select(c => c.Id == src.Id ? updated : c).ToArray() }, selectComponentId: src.Id);
    }

    private void ApplyEdit(Func<VehicleEngineeringProject, VehicleEngineeringProject> edit, string? selectComponentId)
    {
        _undo.Push(_project);
        _redo.Clear();
        _project = VehicleProjectWorkflow.MarkEdited(edit(_project));
        RebuildUiState(selectComponentId);
        ProjectChanged?.Invoke();
    }

    private void RebuildCatalogRows()
    {
        string? prevId = _selectedCatalogItem?.CatalogId;
        CatalogItems.Clear();
        foreach (var e in Catalog.Entries) CatalogItems.Add(new CatalogDisplayRow(e));
        SelectedCatalogItem = CatalogItems.FirstOrDefault(r => r.CatalogId == prevId) ?? CatalogItems.FirstOrDefault();
    }

    private void RebuildUiState(string? preferSelectId = null)
    {
        string? keepId = preferSelectId ?? _selectedComponentRow?.Id;
        string fp = VehicleProjectWorkflow.ComputeDesignFingerprint(_project);
        _report = EngineeringMath.Analyze(_project, fp);

        Components.Clear();
        foreach (var c in _project.Components) Components.Add(new ComponentListRow(c));
        _selectedComponentRow = keepId is null ? Components.FirstOrDefault() : Components.FirstOrDefault(r => r.Id == keepId);
        SyncSelectedComponentFields();

        SummaryMetrics.Clear();
        var m = _report.MassAndInertia;
        var a = _report.Actuation;
        var e = _report.Energy;
        var h = _report.Hydrostatics;
        static string N(double? v, string fmt = "0.###") => v.HasValue && double.IsFinite(v.Value) ? v.Value.ToString(fmt, CultureInfo.InvariantCulture) : "N/A";
        SummaryMetrics.Add(new(L["eng.metric.totalMass"], N(m.TotalMassKg), "kg", m.BreakdownMode.ToString()));
        SummaryMetrics.Add(new(L["eng.metric.emptyHull"], N(m.EmptyHullMassKg), "kg", "Hull only"));
        SummaryMetrics.Add(new(L["eng.metric.cg"], $"({N(m.CenterOfMassM.X)}, {N(m.CenterOfMassM.Y)}, {N(m.CenterOfMassM.Z)})", "m (FLU)", "Calculated"));
        SummaryMetrics.Add(new(L["eng.metric.inertiaDiag"], $"({N(m.RuntimeDiagonalInertiaKgM2.X)}, {N(m.RuntimeDiagonalInertiaKgM2.Y)}, {N(m.RuntimeDiagonalInertiaKgM2.Z)})", "kg·m²", m.InertiaApproximationLabel));
        SummaryMetrics.Add(new(L["eng.metric.offDiagLoss"], N(m.OffDiagonalInertiaLossNorm, "0.####"), "kg·m²", "Runtime diagonal-only"));
        SummaryMetrics.Add(new(L["eng.metric.maxSurge"], $"{N(a.MaxForwardSurgeN, "0.#")} / {N(a.MaxReverseSurgeN, "0.#")}", "N", $"Rank {a.WrenchMatrixRank6Dof}/6"));
        SummaryMetrics.Add(new(L["eng.metric.maxYaw"], $"+{N(a.MaxPositiveYawNm, "0.##")} / {N(a.MaxNegativeYawNm, "0.##")}", "N·m", "τ=(r−c)×F"));
        SummaryMetrics.Add(new(L["eng.metric.usableWh"], $"{N(e.UsableCapacityWh, "0.#")} / {N(e.NominalCapacityWh, "0.#")}", "Wh", $"Reserve {N(e.EffectiveReserveFraction01 * 100, "0.#")}%"));
        SummaryMetrics.Add(new(L["eng.metric.theoEndurance"], N(e.TheoreticalConstantLoadEnduranceHours, "0.##"), "h", "Theoretical constant load"));
        SummaryMetrics.Add(new(L["eng.metric.silEndurance"], N(e.MeasuredSilEnduranceHours, "0.##"), "h", "Observed SIL (separate)"));
        SummaryMetrics.Add(new(L["eng.metric.draft"], h.ScopeStatus == HydrostaticsScopeStatus.OutOfScopeForFamily ? L["eng.outOfScope"] : N(h.IdealPrismaticDraftM, "0.###"), h.ScopeStatus == HydrostaticsScopeStatus.Computed ? "m" : "", h.ScopeStatus.ToString()));

        Findings.Clear();
        foreach (var f in _report.Findings) Findings.Add(new FindingDisplayRow(f));

        foreach (string p in new[]
        {
            nameof(Project), nameof(Report), nameof(ProjectHeader), nameof(ValidationBadgeText), nameof(CanLaunchSil),
            nameof(VisualPhysicalNotice), nameof(BaselineStatusText), nameof(SelectedComponentRow), nameof(HasSelectedComponent),
            nameof(IsSelectedThruster), nameof(CanEditSelectedComponent)
        }) Raise(p);
        RefreshCommands();
    }

    private void SyncSelectedComponentFields()
    {
        _syncingFields = true;
        try
        {
            static string F(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);
            if (SelectedComponent is { } c)
            {
                CompNameText = c.Name;
                CompMassText = F(c.MassKg.Value);
                CompPosXText = F(c.PositionM.X);
                CompPosYText = F(c.PositionM.Y);
                CompPosZText = F(c.PositionM.Z);
                CompRotXText = F(c.RotationDeg.X);
                CompRotYText = F(c.RotationDeg.Y);
                CompRotZText = F(c.RotationDeg.Z);
                CompPowerText = c.NominalPowerWatts is { } pw ? F(pw.Value) : "0";
                CompThrustFwdText = c.Thruster is { } t1 ? F(t1.MaxForwardThrustN) : "0";
                CompThrustRevText = c.Thruster is { } t2 ? F(t2.MaxReverseThrustN) : "0";
            }
            else
            {
                CompNameText = CompMassText = CompPosXText = CompPosYText = CompPosZText =
                CompRotXText = CompRotYText = CompRotZText = CompPowerText = CompThrustFwdText = CompThrustRevText = "";
            }
        }
        finally { _syncingFields = false; }
    }

    private void SyncComparisonRows()
    {
        ComparisonRows.Clear();
        if (_comparison is null) return;
        foreach (var r in _comparison.Metrics) ComparisonRows.Add(r);
        Raise(nameof(Comparison));
    }

    private void RefreshCommands()
    {
        foreach (var cmd in new[]
        {
            CreateBlankCommand, AddFromCatalogCommand, DuplicateComponentCommand, MirrorComponentCommand,
            ToggleLockComponentCommand, RemoveComponentCommand, UndoCommand, RedoCommand, ExportPackageCommand,
            CaptureBaselineACommand, CloneForVariantBCommand, CompareAnalyticalCommand
        }) cmd.Refresh();
    }
}
