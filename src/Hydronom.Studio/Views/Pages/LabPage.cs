using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Fleet;
using Hydronom.Studio.Client.ViewModels;
using Hydronom.Studio.Controls;
using static Hydronom.Studio.Controls.PageKit;

namespace Hydronom.Studio.Views.Pages;

/// <summary>Finished runs of a campaign side by side. The means compare only seeds that every group flew.</summary>
internal sealed class LabPage : FleetPage
{
    private readonly InsightTable _groups = new("Auto,Auto,Auto,Auto,Auto,Auto,*"), _runs = new("Auto,Auto,Auto,Auto,Auto,Auto,Auto,Auto,Auto,*"), _pair = new("Auto,Auto,*");
    private readonly TextBlock _where = Text("", 12, PlotInk.Muted);
    private IReadOnlyList<ExperimentRow> _all = [], _shownRows = [];
    private int _unfinished, _first = -1, _second = -1;
    private string _folder = "", _variant = "";
    private bool _reading;

    public LabPage() => _runs.Chosen += i => { (_first, _second) = i == _second ? (_first, -1) : (_second, i); if (_first == _second) _first = -1; Fill(); };

    protected override Control Build()
    {
        foreach (Control c in new Control[] { _groups, _runs, _pair, _where }) (c.Parent as Panel)?.Children.Remove(c);
        if (_folder.Length == 0) _folder = Fleet.ExperimentsFolder;
        var pick = new Button { Content = Tr("fleet.openFolder") };
        pick.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is { } top && (await top.StorageProvider.OpenFolderPickerAsync(new() { Title = Tr("fleet.openFolder") })) is [var chosen] && chosen.TryGetLocalPath() is { } path) { _folder = path; await ReadAsync(); }
        };
        var again = new Button { Content = Tr("fleet.lab.refresh") };
        again.Click += async (_, _) => await ReadAsync();
        var open = new Button { Content = Tr("fleet.lab.replay") };
        open.Click += async (_, _) => { if (_second >= 0 && _second < _shownRows.Count && Fleet.CanConfigure) await Fleet.OpenAsync(_shownRows[_second].Folder); };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { pick, again, open, Choice([("", Tr("fleet.talk.all")), ("normal", "Normal"), ("storm", Tr("fleet.lab.storm")), ("torrent", Tr("fleet.lab.torrent"))], _variant, v => { _variant = v; (_first, _second) = (-1, -1); Fill(); }), _where } };
        _groups.Empty = _runs.Empty = "fleet.lab.none";
        _pair.Empty = "fleet.lab.pick";
        if (_all.Count == 0) _ = ReadAsync(); else Fill();
        return Lay("3*,2*", "Auto,*,2*", (bar, 0, 0, 2, 1), (Card(Tr("fleet.lab.groups"), new Panel { Children = { _groups } }, Tr("fleet.lab.groupsNote")), 0, 1, 1, 1), (Card(Tr("fleet.lab.pair"), new Panel { Children = { _pair } }), 1, 1, 1, 2), (Card(Tr("fleet.lab.runs"), new Panel { Children = { _runs } }), 0, 2, 1, 1));
    }

    public override void Show(FleetSceneV1 scene, FleetHistory history, FleetFrameV1 frame) { }

    public override void Choose(string what)
    {
        _folder = what;
        (_all, _unfinished) = (FleetInsight.Experiments(what, out int left), left); // A capture waits for it.
        (_first, _second) = (_all.Count > 1 ? 0 : -1, _all.Count > 1 ? 1 : -1);
        Content = Build();
    }

    private async Task ReadAsync()
    {
        if (_reading) return;
        _reading = true;
        try
        {
            string folder = _folder;
            var found = await Task.Run(() => (FleetInsight.Experiments(folder, out int left), left));
            if (folder != _folder) return; // Another folder was chosen in the meantime.
            (_all, _unfinished) = found;
            (_first, _second) = (-1, -1);
        }
        finally { _reading = false; }
        Fill();
    }

    private static string Group(string g) => T.Find("fleet.lab.group." + g) is { } name ? $"{g} · {name}" : g;

    private void Fill()
    {
        _where.Text = Tr("fleet.lab.where", _folder, _all.Count, _unfinished);
        _shownRows = [.. _all.Where(r => _variant.Length == 0 || r.Variant == _variant)];
        _groups.Show([Tr("fleet.lab.group"), Tr("fleet.lab.count"), Tr("fleet.lab.served"), Tr("fleet.lab.share"), Tr("fleet.lab.unsafe"), Tr("fleet.lab.deck"), "km"],
            [.. FleetInsight.Groups(_shownRows).Select(g => new InsightCell[] { Group(g.Group), g.Runs.ToString(), N(g.Served, "0.00"), g.People > 0 ? (100 * g.Served / g.People).ToString("0") + " %" : "—", Cell(g.Unsafe.ToString(), g.Unsafe > 0 ? InsightTone.Bad : InsightTone.Good), g.DeckWh is { } w ? N(w) : Cell("—", InsightTone.Absent), N(g.Km) })]);
        _runs.Show([Tr("fleet.lab.run"), Tr("fleet.lab.group"), Tr("fleet.seed"), Tr("fleet.col.state"), Tr("fleet.lab.served"), Tr("fleet.lab.collisions"), Tr("fleet.lab.groundings"), Tr("fleet.lab.reserve"), Tr("fleet.lab.deck"), Tr("fleet.lab.commit")],
            [.. _shownRows.Select(r => new InsightCell[] { r.RunId, r.Group, r.Seed.ToString(), Cell(T.Find("fleet.outcome." + r.Result) ?? r.Result, r.Safe ? InsightTone.Plain : InsightTone.Bad), r.People > 0 ? $"{r.Served} / {r.People}" : "—", Cell(r.Collisions.ToString(), r.Collisions > 0 ? InsightTone.Bad : InsightTone.Plain), Cell(r.Groundings.ToString(), r.Groundings > 0 ? InsightTone.Bad : InsightTone.Plain),
                r.LeastReserveWh is { } w ? Cell("+" + N(w) + " Wh", w < 0 ? InsightTone.Bad : InsightTone.Plain) : Cell("—", InsightTone.Absent), r.DeckWh is { } d ? N(d) + " Wh" : Cell("—", InsightTone.Absent), r.Commit.Length > 8 ? r.Commit[..8] : r.Commit })], _second);
        ExperimentRow? a = _first >= 0 && _first < _shownRows.Count ? _shownRows[_first] : null, b = _second >= 0 && _second < _shownRows.Count ? _shownRows[_second] : null;
        InsightCell[] Line(string key, Func<ExperimentRow, string> of) => [Tr(key), a is null ? Cell("—", InsightTone.Absent) : Cell(of(a)), b is null ? Cell("—", InsightTone.Absent) : Cell(of(b))];
        _pair.Show(["", a?.RunId ?? "—", b?.RunId ?? "—"], a is null && b is null ? [] :
            [Line("fleet.lab.group", r => Group(r.Group)), Line("fleet.lab.variant", r => r.Variant), Line("fleet.seed", r => r.Seed.ToString()), Line("fleet.lab.served", r => $"{r.Served} / {r.People}"), Line("fleet.lab.collisions", r => r.Collisions.ToString()), Line("fleet.lab.groundings", r => r.Groundings.ToString()), Line("fleet.lab.violations", r => r.ReserveViolations.ToString()),
             Line("fleet.lab.reserve", r => r.LeastReserveWh is { } w ? N(w) + " Wh" : "—"), Line("fleet.lab.deck", r => r.DeckWh is { } w ? N(w) + " Wh" : "—"), Line("fleet.lab.length", r => Clock(r.EndS)), Line("fleet.lab.distance", r => N(r.DistanceKm) + " km"), Line("fleet.net.share", r => double.IsNaN(r.Loss) ? "—" : N(100 * r.Loss) + " %"), Line("fleet.lab.commit", r => r.Commit.Length > 8 ? r.Commit[..8] : r.Commit)]);
    }
}
