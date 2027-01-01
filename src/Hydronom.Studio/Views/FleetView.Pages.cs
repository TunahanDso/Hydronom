using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Controls;
using Hydronom.Studio.Views.Pages;

namespace Hydronom.Studio.Views;

public enum OperationPage { Live, Map, Talk, Network, Energy, Health, Decision, Timeline, Docking, World, Lab }

/// <summary>The pages of the operation. The live picture never goes away: beside a page it stays in the corner, and the alarms stay under it.</summary>
public sealed partial class FleetView
{
    private readonly Dictionary<OperationPage, FleetPage> _pages = [];
    private OperationPage _page;
    private long _pageAt;

    private void FillPages()
    {
        PageTabs.Children.Clear();
        // An operation at sea has no basin and no calls of this kind. Its pages would stand empty, so they are not offered.
        bool basin = _fleet?.IsBasin == true;
        int n = 0;
        foreach (var page in Enum.GetValues<OperationPage>())
        {
            if (!basin && page is OperationPage.Map or OperationPage.Docking or OperationPage.World) { n++; continue; }
            var tab = new ToggleButton { Content = Localizer.Instance["fleet.page." + page], Tag = page, IsChecked = page == _page, MinHeight = 28, Padding = new Thickness(12, 4), BorderThickness = new Thickness(0, 0, 0, 2), CornerRadius = new CornerRadius(4, 4, 0, 0), Background = Brushes.Transparent, BorderBrush = page == _page ? PlotInk.Of(PageKit.Core) : Brushes.Transparent };
            if (n is < 10) ToolTip.SetTip(tab, $"Ctrl+{(n + 1) % 10}");
            tab.Click += (_, _) => ShowPage(page);
            PageTabs.Children.Add(tab);
            n++;
        }
        if (!basin && _page is OperationPage.Map or OperationPage.Docking or OperationPage.World) ShowPage(OperationPage.Live);
        if (_pages.TryGetValue(_page, out var open) && _fleet is not null) { open.Attach(_fleet); ShowPageNow(true); }
    }

    public void ShowPage(OperationPage page)
    {
        _page = page;
        foreach (var tab in PageTabs.Children.OfType<ToggleButton>()) (tab.IsChecked, tab.BorderBrush) = (Equals(tab.Tag, page), Equals(tab.Tag, page) ? PlotInk.Of(PageKit.Core) : Brushes.Transparent);
        if (page == OperationPage.Live) PageHost.Child = null;
        else
        {
            if (!_pages.TryGetValue(page, out var view))
                _pages[page] = view = page switch
                {
                    OperationPage.Map => new MapPage(), OperationPage.Talk => new TalkPage(), OperationPage.Network => new NetworkPage(), OperationPage.Energy => new EnergyPage(), OperationPage.Health => new HealthPage(),
                    OperationPage.Decision => new DecisionPage(), OperationPage.Timeline => new TimelinePage(), OperationPage.Docking => new DockingPage(), OperationPage.World => new WorldPage(), _ => new LabPage()
                };
            if (_fleet is not null) view.Attach(_fleet);
            PageHost.Child = view;
        }
        ArrangeBody();
        ShowPageNow(true);
    }

    internal FleetPage? OpenPage => PageHost.Child as FleetPage;

    private void AttachPage() { if (OpenPage is { } page && _fleet is not null) page.Attach(_fleet); ShowPageNow(true); }

    private void ShowPageNow(bool now = false)
    {
        if (OpenPage is not { } page || _fleet is not { Scene: { } scene, History: { } history, Frame: { } frame }) return;
        // While it plays, a table that changes more often than this cannot be read.
        if (!now && Scene is not { Stepped: true } && Environment.TickCount64 - _pageAt < (_fleet.IsPlaying ? 400 : 60)) return;
        _pageAt = Environment.TickCount64;
        page.Show(scene, history, frame);
    }

    private void ArrangeBody()
    {
        bool on = PanelsButton.IsChecked == true, page = _page != OperationPage.Live && on, narrow = Bounds.Width < 1700;
        LeftSide.IsVisible = on && !(page && narrow);
        PageHost.IsVisible = page;
        Overlays.IsVisible = !page;
        var columns = !on ? "0,0,*,0,0" : page && narrow ? "0,0,*,4,330" : "336,4,*,4,330";
        if (_columns != columns) Body.ColumnDefinitions = new(_columns = columns);
        double corner = page ? Math.Clamp(Body.Bounds.Height * 0.3, 150, 230) : 0;
        Grid.SetColumn(Pictures, page ? 4 : 2);
        (Pictures.Height, Pictures.VerticalAlignment) = page ? (corner, VerticalAlignment.Top) : (double.NaN, VerticalAlignment.Stretch);
        RightSide.Margin = new Thickness(0, page ? corner + 4 : 0, 0, 0);
        bool map = !page || _page is OperationPage.Talk or OperationPage.Network && Body.Bounds.Height > 760;
        MapArea.IsVisible = map;
        RightRows.RowDefinitions[0].Height = new(map ? Math.Clamp(RightSide.Bounds.Height - 260, 80, page ? 200 : 320) : 0);
        Charts.MaxHeight = TalkPanel.MaxHeight = page ? 0 : double.PositiveInfinity;
    }

    private string _columns = "336,4,*,4,330";
}
