using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Fleet;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.ViewModels;
using Hydronom.Studio.Controls;
using static Hydronom.Studio.Controls.PageKit;

namespace Hydronom.Studio.Views.Pages;

/// <summary>A page of the operation beside the live picture. It reads the model at the shown time and keeps nothing that the record does not hold.</summary>
internal abstract class FleetPage : UserControl
{
    private readonly List<(TextBlock Text, string Key)> _labels = [];
    protected FleetViewModel Fleet { get; private set; } = null!;
    protected static Localizer T => Localizer.Instance;

    /// <summary>Called again in another language or for another operation.</summary>
    public void Attach(FleetViewModel fleet) { Fleet = fleet; _labels.Clear(); Content = Build(); }
    protected abstract Control Build();
    /// <summary>Called a few times in a second while the page is open and a frame is there.</summary>
    public abstract void Show(FleetSceneV1 scene, FleetHistory history, FleetFrameV1 frame);

    /// <summary>Chooses what a capture plan or another page asks for.</summary>
    public virtual void Choose(string what) { }

    protected string NameOf(string id) => ReliefText.Place(id, Fleet.Scene, T);
    protected string CallOf(string id) => FleetViewModel.TaskName(id, T, Fleet.Scene);
    protected string ColorOf(string id) => Fleet.Scene is { } s && Array.FindIndex(s.Vehicles, v => v.Id == id) is >= 0 and var i ? FleetSceneBuilder.ColorOf(i) : "#D8DEE6";
    protected static string Clock(double t) => FleetViewModel.Clock(t);
    protected static InsightTone ToneOf(string state) => state switch { "Completed" or "Served" => InsightTone.Good, "Failed" or "Rejected" or "Expired" or "Cancelled" or "Unreached" => InsightTone.Bad, "Requested" or "Evaluating" or "Reassigned" => InsightTone.Warn, _ => InsightTone.Plain };

    /// <summary>A row of buttons of which one is down.</summary>
    protected static StackPanel Choice(IReadOnlyList<(string Value, string Name)> choices, string chosen, Action<string> choose)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var (value, name) in choices)
        {
            var b = new ToggleButton { Content = name, IsChecked = value == chosen, MinHeight = 26, Padding = new Thickness(10, 3) };
            b.Click += (_, _) => { foreach (var o in row.Children.OfType<ToggleButton>()) o.IsChecked = ReferenceEquals(o, b); choose(value); };
            row.Children.Add(b);
        }
        return row;
    }

    protected IReadOnlyList<(string, string)> Nodes(bool station = true) => [.. station ? new[] { ("GROUND", NameOf("GROUND")) } : [], .. (Fleet.Scene?.Vehicles ?? []).Select(v => (v.Id, v.Name))];
}
