using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Commissioning;
using Hydronom.Studio.Client.Workspace;

namespace Hydronom.Studio.Client.ViewModels;

/// <summary>
/// Portable MVVM shell ViewModel for Hydronom Studio (HYD-F08-01).
/// Strictly zero fabricated telemetry when Gateway is unavailable or observations are absent.
/// </summary>
public sealed partial class StudioShellViewModel : INotifyPropertyChanged
{
    public const string MissingValueMarker = "—";
    public const string NotObservedLabel = "Not observed";

    private readonly StudioWorkspaceStore _workspaceStore;

    private string _gatewayAddress = "http://127.0.0.1:5186";
    private string _connectionStatus = "Not monitoring";
    private bool _isMonitoring;
    private StudioModuleTab _selectedTab = StudioModuleTab.OverviewOps;
    private StudioWorkspaceDocument? _activeWorkspace;
    private string? _activeWorkspacePath;
    private bool _isWorkspaceReadOnly;
    private bool _hasUnsavedChanges;
    private string _workspaceStatusMessage = "No workspace loaded";

    private string _runtimeLink = MissingValueMarker;
    private string _messagesReceived = MissingValueMarker;
    private string _reportedVehicle = MissingValueMarker;
    private string _runtimeSensorSummary = MissingValueMarker;
    private string _lastIngressUtc = MissingValueMarker;
    private string _lastVehicleTelemetryUtc = MissingValueMarker;
    private string _observedSummary = "No Gateway observation.";
    private bool _hasLiveObservation;

    public StudioShellViewModel(StudioWorkspaceStore? workspaceStore = null)
    {
        _workspaceStore = workspaceStore ?? new StudioWorkspaceStore();
        Commissioning = new AutonomousCommissioningWorkspaceModel();
    }

    public AutonomousCommissioningWorkspaceModel Commissioning { get; }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string GatewayAddress
    {
        get => _gatewayAddress;
        set => SetField(ref _gatewayAddress, value);
    }

    public string ConnectionStatus
    {
        get => _connectionStatus;
        private set => SetField(ref _connectionStatus, value);
    }

    public bool IsMonitoring
    {
        get => _isMonitoring;
        private set => SetField(ref _isMonitoring, value);
    }

    public StudioModuleTab SelectedTab
    {
        get => _selectedTab;
        set
        {
            if (SetField(ref _selectedTab, value) && _activeWorkspace is not null && !_isWorkspaceReadOnly)
            {
                _activeWorkspace = _activeWorkspace with { SelectedTab = value };
                HasUnsavedChanges = true;
            }
        }
    }

    public int SelectedTabIndex
    {
        get => (int)_selectedTab;
        set
        {
            if (Enum.IsDefined(typeof(StudioModuleTab), value))
            {
                SelectedTab = (StudioModuleTab)value;
                OnPropertyChanged();
            }
        }
    }

    public StudioWorkspaceDocument? ActiveWorkspace
    {
        get => _activeWorkspace;
        private set => SetField(ref _activeWorkspace, value);
    }

    public string WorkspaceName => _activeWorkspace?.Name ?? "Untitled Session";
    public string ActiveProfileId => _activeWorkspace?.ActiveProfileId ?? MissingValueMarker;
    public long WorkspaceRevision => _activeWorkspace?.Revision ?? 0;

    public bool IsWorkspaceReadOnly
    {
        get => _isWorkspaceReadOnly;
        private set => SetField(ref _isWorkspaceReadOnly, value);
    }

    public bool HasUnsavedChanges
    {
        get => _hasUnsavedChanges;
        private set => SetField(ref _hasUnsavedChanges, value);
    }

    public string WorkspaceStatusMessage
    {
        get => _workspaceStatusMessage;
        private set => SetField(ref _workspaceStatusMessage, value);
    }

    public string RuntimeLink { get => _runtimeLink; private set => SetField(ref _runtimeLink, value); }
    public string MessagesReceived { get => _messagesReceived; private set => SetField(ref _messagesReceived, value); }
    public string ReportedVehicle { get => _reportedVehicle; private set => SetField(ref _reportedVehicle, value); }
    public string RuntimeSensorSummary { get => _runtimeSensorSummary; private set => SetField(ref _runtimeSensorSummary, value); }
    public string LastIngressUtc { get => _lastIngressUtc; private set => SetField(ref _lastIngressUtc, value); }
    public string LastVehicleTelemetryUtc { get => _lastVehicleTelemetryUtc; private set => SetField(ref _lastVehicleTelemetryUtc, value); }
    public string ObservedSummary { get => _observedSummary; private set => SetField(ref _observedSummary, value); }
    public bool HasLiveObservation { get => _hasLiveObservation; private set => SetField(ref _hasLiveObservation, value); }

    public StudioWorkspaceOpenResult OpenWorkspace(string filePath, bool readOnly = false)
    {
        var result = _workspaceStore.Open(filePath, readOnly);
        WorkspaceStatusMessage = result.Message;

        if (result.Document is not null)
        {
            ActiveWorkspace = result.Document;
            _activeWorkspacePath = result.FilePath;
            IsWorkspaceReadOnly = result.IsReadOnly;
            GatewayAddress = result.Document.GatewayOrigin;
            _selectedTab = result.Document.SelectedTab;
            HasUnsavedChanges = false;
            OnPropertyChanged(nameof(SelectedTab));
            OnPropertyChanged(nameof(SelectedTabIndex));
            OnPropertyChanged(nameof(WorkspaceName));
            OnPropertyChanged(nameof(ActiveProfileId));
            OnPropertyChanged(nameof(WorkspaceRevision));
        }

        return result;
    }

    public StudioWorkspaceSaveResult SaveActiveWorkspace()
    {
        if (_activeWorkspace is null || string.IsNullOrWhiteSpace(_activeWorkspacePath))
        {
            return new StudioWorkspaceSaveResult(WorkspaceSaveStatus.FailedValidation, null, "No workspace path bound.");
        }

        var draft = _activeWorkspace with
        {
            GatewayOrigin = GatewayAddress,
            SelectedTab = SelectedTab
        };

        var result = _workspaceStore.SaveTransactional(_activeWorkspacePath, draft, _activeWorkspace.Revision, _isWorkspaceReadOnly);
        WorkspaceStatusMessage = result.Message;

        if (result.Status == WorkspaceSaveStatus.Saved && result.SavedDocument is not null)
        {
            ActiveWorkspace = result.SavedDocument;
            HasUnsavedChanges = false;
            OnPropertyChanged(nameof(WorkspaceRevision));
        }

        return result;
    }

    public void SetMonitoringState(bool monitoring, string statusMessage)
    {
        IsMonitoring = monitoring;
        ConnectionStatus = statusMessage;
        if (!monitoring)
        {
            ClearGatewayObservation("No current Gateway observation.");
        }
    }

    /// <summary>
    /// Applies a real <see cref="RuntimeStatusV1"/> snapshot from Gateway without fabricating any missing fields.
    /// </summary>
    public void ApplyGatewayStatus(RuntimeStatusV1 status)
    {
        ArgumentNullException.ThrowIfNull(status);

        HasLiveObservation = true;
        ConnectionStatus = "Gateway responding";
        RuntimeLink = RuntimeObservation.LinkLabel(status);
        MessagesReceived = status.ReceivedMessages.ToString("N0", CultureInfo.InvariantCulture);
        ReportedVehicle = status.ObservedVehicleId is { Length: > 0 } id
            ? $"{id} · {RuntimeObservation.Freshness(status.ObservedUtc, status.LastVehicleTelemetryUtc)}"
            : NotObservedLabel;
        RuntimeSensorSummary = status.RuntimeSensorHealthy is { } healthy
            ? $"{(healthy ? "Reported healthy" : "Reported unhealthy")} · {RuntimeObservation.Freshness(status.ObservedUtc, status.LastRuntimeSensorObservationUtc)}"
            : NotObservedLabel;
        LastIngressUtc = FormatTime(status.LastIngressUtc);
        LastVehicleTelemetryUtc = FormatTime(status.LastVehicleTelemetryUtc);
        ObservedSummary = $"Gateway observation (UTC): {FormatTime(status.ObservedUtc)}";
    }

    /// <summary>
    /// Handles connection error or disconnect by clearing all live observations immediately so
    /// stale or fabricated values are NEVER displayed.
    /// </summary>
    public void ApplyGatewayError(string errorMessage, bool isTimeout = false)
    {
        ClearGatewayObservation("No current Gateway observation.");
        ConnectionStatus = isTimeout
            ? "Gateway request timed out · retrying"
            : $"Gateway observation unavailable · {errorMessage}";
    }

    public void ClearGatewayObservation(string summaryText)
    {
        HasLiveObservation = false;
        RuntimeLink = MissingValueMarker;
        MessagesReceived = MissingValueMarker;
        ReportedVehicle = MissingValueMarker;
        RuntimeSensorSummary = MissingValueMarker;
        LastIngressUtc = MissingValueMarker;
        LastVehicleTelemetryUtc = MissingValueMarker;
        ObservedSummary = summaryText;
    }

    private static string FormatTime(DateTimeOffset? value) =>
        value?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? NotObservedLabel;

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
