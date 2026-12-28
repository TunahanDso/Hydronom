using System.Collections.ObjectModel;
using System.Globalization;
using Hydronom.Studio.Client.Experiments;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.Simulation;

namespace Hydronom.Studio.Client.ViewModels;

/// <summary>A run that can be compared. It is loaded when it is chosen.</summary>
public sealed class CompareCandidate(string id, string title, string detail, Func<ComparedRun> load, Action<CompareCandidate> changed) : ObservableObject
{
    private bool _isOn;
    public string Id { get; } = id;
    public string Title { get; } = title;
    public string Detail { get; } = detail;
    internal Func<ComparedRun> Load { get; } = load;
    public bool IsOn { get => _isOn; set { if (Set(ref _isOn, value)) changed(this); } }
    internal void Clear() { _isOn = false; Raise(nameof(IsOn)); }
}

/// <summary>A chosen run with its fixed colour slot.</summary>
public sealed record ComparedEntry(ComparedRun Run, int Slot)
{
    public string Label => Run.Label;
    public string Treatment => string.Join(" · ", Run.Treatment.Select(t => $"{Localizer.Instance.Find("compare.treatment." + t.Key) ?? t.Key}: {t.Value}"));
}

/// <summary>Values of one metric in the order of the chosen runs.</summary>
public sealed record CompareMetricRow(string Label, IReadOnlyList<string> Values);

/// <summary>
/// Puts recorded runs side by side. It draws and lists what the recordings hold. Statistics over many runs belong to the Intelligence Lab, so none are
/// calculated here, and differences are shown for matched runs only.
/// </summary>
public sealed class ComparisonViewModel : ObservableObject
{
    private readonly Action<Action> _post;
    private readonly Action<Exception> _failed;
    private readonly List<CompareCandidate> _lab = [];
    private List<ComparedEntry> _runs = [];
    private IReadOnlyList<ConditionDifference> _differences = [];
    private int _axis, _quantity;
    private string? _event, _filter = "";
    private IReadOnlyList<SimulationRunArchive.Entry> _recordings = [];

    public ComparisonViewModel(Action<Action> post, Action<Exception> failed)
    {
        (_post, _failed) = (post, failed);
        ClearCommand = new(() => { foreach (var c in Candidates.Where(c => c.IsOn).ToArray()) c.IsOn = false; }, () => _runs.Count > 0);
    }

    public ObservableCollection<CompareCandidate> Candidates { get; } = [];
    public IReadOnlyList<ComparedEntry> Runs => _runs;
    public ObservableCollection<CompareMetricRow> Metrics { get; } = [];
    public ObservableCollection<CompareMetricRow> Conditions { get; } = [];
    public RelayCommand ClearCommand { get; }
    /// <summary>Runs, axis or quantity changed, so the plots have to be drawn again.</summary>
    public event Action? Changed;

    public string Filter { get => _filter ?? ""; set { if (Set(ref _filter, value)) Rebuild(); } }
    public IReadOnlyList<string> Axes => Enum.GetNames<ComparisonAxis>().Select(n => L("compare.axis." + n)).ToArray();
    public IReadOnlyList<string> Quantities => Enum.GetNames<ComparisonQuantity>().Select(n => L("compare.quantity." + n)).ToArray();
    public int AxisIndex { get => _axis; set { if (value >= 0 && Set(ref _axis, value)) { Raise(nameof(AxisNote)); Raise(nameof(AlignsByEvent)); Redraw(); } } }
    public int QuantityIndex { get => _quantity; set { if (value >= 0 && Set(ref _quantity, value)) Redraw(); } }
    public ComparisonAxis Axis => (ComparisonAxis)_axis;
    public ComparisonQuantity Quantity => (ComparisonQuantity)_quantity;
    public bool AlignsByEvent => Axis == ComparisonAxis.Event;
    /// <summary>What the chosen alignment can and cannot tell.</summary>
    public string AxisNote => L($"compare.axis.{Axis}.note");
    public IReadOnlyList<string> Events { get; private set; } = [];
    public IReadOnlyList<string> EventTexts => Events.Select(EventText).ToArray();
    public int EventIndex { get => _event is null ? -1 : Events.ToList().IndexOf(_event); set { if (value >= 0 && value < Events.Count && _event != Events[value]) { _event = Events[value]; Raise(); Redraw(); } } }
    public string? AlignedEvent => _event;

    public bool HasRuns => _runs.Count > 0;
    public bool IsMatched => _runs.Count > 1 && _differences.Count == 0;
    public bool IsUnmatched => _differences.Count > 0;
    public string MatchText => _runs.Count < 2 ? L("compare.chooseTwo") : IsMatched ? L("compare.matched")
        : Localizer.Instance.Format(_differences.All(d => d.IsUnknown) ? "compare.unknown" : "compare.unmatched", string.Join(", ", _differences.Select(d => ConditionText(d.Key))));

    private static string L(string key) => Localizer.Instance[key];
    private static string ConditionText(string key) => Localizer.Instance.Find("compare.condition." + key) ?? key;
    private static string EventText(string key) => key.Split(':', 2) is [var kind, var value] ? $"{L("compare.event." + kind)} {value}" : L("compare.event." + key);

    // ---- Candidates ---------------------------------------------------------------------------------------------
    public void ShowRecordings(IReadOnlyList<SimulationRunArchive.Entry> entries)
    {
        _recordings = entries;
        Rebuild();
    }

    public void OpenLab(string file)
    {
        var runs = ComparedRun.LoadLab(file);
        _lab.Clear();
        _lab.AddRange(runs.Select(r => new CompareCandidate(r.Id, r.Label, $"{L("compare.lab")} · {Localizer.Instance.Find("result." + r.Metrics.Outcome) ?? r.Metrics.Outcome}", () => r, OnChosen)));
        Rebuild();
    }

    private void Rebuild()
    {
        var kept = Candidates.ToDictionary(c => c.Id);
        var next = _lab.Concat(_recordings.Where(e => e.Manifest != null).Select(e => kept.GetValueOrDefault(e.Directory) ?? FromRecording(e)));
        var shown = next.Where(c => c.IsOn || Filter.Length == 0 || c.Title.Contains(Filter, StringComparison.OrdinalIgnoreCase) || c.Detail.Contains(Filter, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (shown.SequenceEqual(Candidates)) return;
        Candidates.Clear();
        foreach (var c in shown) Candidates.Add(c);
    }

    private CompareCandidate FromRecording(SimulationRunArchive.Entry e)
    {
        var m = e.Manifest!;
        string twin = m.Request?.TwinMode ?? "Shadow", title = $"{m.StartedUtc.ToLocalTime():MM-dd HH:mm:ss} · {twin} · {m.Request?.Seed ?? 1337}";
        return new(e.Directory, title, $"{m.ProfileId} · {L("result." + m.Result.Outcome)}", () => ComparedRun.From(SimulationRunArchive.Load(e.Directory), e.Directory, title), OnChosen);
    }

    /// <summary>Chooses exactly these recordings. The first one becomes the reference.</summary>
    public void Choose(IEnumerable<string> directories)
    {
        foreach (var c in Candidates.ToArray()) c.IsOn = false;
        foreach (string id in directories) if (Candidates.FirstOrDefault(c => c.Id == id) is { } c) c.IsOn = true;
    }

    private void OnChosen(CompareCandidate c)
    {
        if (!c.IsOn)
        {
            if (_runs.RemoveAll(r => r.Run.Id == c.Id) > 0) RefreshRuns();
            return;
        }
        if (Candidates.Count(x => x.IsOn) > RunComparison.MaxRuns)
        {
            c.Clear();
            _failed(new InvalidOperationException(Localizer.Instance.Format("compare.tooMany", RunComparison.MaxRuns)));
            return;
        }
        Loading = LoadAsync(c);
    }

    /// <summary>The last load, for tests.</summary>
    public Task Loading { get; private set; } = Task.CompletedTask;

    private async Task LoadAsync(CompareCandidate c)
    {
        var before = Loading;
        ComparedRun? run = null;
        Exception? error = null;
        try { run = await Task.Run(c.Load).ConfigureAwait(false); }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException) { error = e; }
        await before.ConfigureAwait(false);
        var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _post(() =>
        {
            if (error != null) { c.Clear(); _failed(error); }
            else if (c.IsOn && _runs.All(r => r.Run.Id != c.Id))
            {
                // A run keeps its colour while others come and go.
                int slot = Enumerable.Range(0, RunComparison.MaxRuns).First(i => _runs.All(r => r.Slot != i));
                _runs = [.. _runs.Append(new(run!, slot)).OrderBy(r => r.Slot)];
                RefreshRuns();
            }
            shown.SetResult();
        });
        await shown.Task.ConfigureAwait(false);
    }

    // ---- Tables ---------------------------------------------------------------------------------------------------
    internal void Relabel()
    {
        foreach (string n in new[] { nameof(Axes), nameof(Quantities), nameof(AxisIndex), nameof(QuantityIndex), nameof(AxisNote) }) Raise(n);
        RefreshRuns();
    }

    private void Redraw() => Changed?.Invoke();

    private void RefreshRuns()
    {
        var runs = _runs.Select(r => r.Run).ToArray();
        _differences = RunComparison.Differences(runs);
        Events = RunComparison.CommonEvents(runs);
        if (_event is null || !Events.Contains(_event)) _event = Events.FirstOrDefault();

        Metrics.Clear();
        Conditions.Clear();
        if (runs.Length > 0)
        {
            void Text(string key, Func<ComparedRun, string> read) => Metrics.Add(new(L("compare.metric." + key), runs.Select(read).ToArray()));
            // The first run is the reference. Without equal conditions a difference has no meaning, so it is left out.
            void Value(string key, Func<ComparedMetrics, double?> read, string format) => Metrics.Add(new(L("compare.metric." + key), runs.Select((r, i) =>
                Show.N(read(r.Metrics), format) + (i > 0 && IsMatched && read(r.Metrics) is { } v && read(runs[0].Metrics) is { } reference ? $"  ({(v - reference).ToString("+" + format + ";-" + format + ";0", CultureInfo.InvariantCulture)})" : "")).ToArray()));
            Text("outcome", r => Localizer.Instance.Find("result." + r.Metrics.Outcome) ?? r.Metrics.Outcome);
            Value("arrival", m => m.ArrivalSeconds, "0.00");
            Text("waypoints", r => r.Metrics.Waypoints is { } n ? $"{n} / {r.Metrics.WaypointCount}" : "—");
            Value("path", m => m.PathM, "0.00");
            Value("energy", m => m.EnergyWh, "0.0000");
            Value("clearance", m => m.MinClearanceM, "0.00");
            // The two sources define their prediction error differently, so each has a row of its own.
            foreach (string basis in runs.Select(r => r.Metrics.PredictionBasis).Distinct()) Value("prediction." + basis, m => m.PredictionBasis == basis ? m.PredictionRmseM : null, "0.0000");
            foreach (var d in _differences) Conditions.Add(new(ConditionText(d.Key), d.Values.Select(v => v is null ? L("compare.notGiven") : v.Length > 28 ? v[..28] + "…" : v).ToArray()));
        }
        foreach (string n in new[] { nameof(Runs), nameof(HasRuns), nameof(IsMatched), nameof(IsUnmatched), nameof(MatchText), nameof(Events), nameof(EventTexts), nameof(EventIndex) }) Raise(n);
        ClearCommand.Refresh();
        Redraw();
    }
}
