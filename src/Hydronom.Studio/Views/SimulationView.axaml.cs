using Avalonia.Controls;
using Avalonia.Interactivity;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.ViewModels;
using Hydronom.Studio.Client.Visualization;
using Hydronom.Studio.Controls;

namespace Hydronom.Studio.Views;

public sealed partial class SimulationView : UserControl
{
    private SceneViewport? _second;

    public SimulationView()
    {
        InitializeComponent();
        Viewport.CameraChanged += SyncCamera;
        CameraBox.Changed += SyncCamera;
        Localizer.Instance.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Localizer.Language)) BuildLabels(); };
        DataContextChanged += (_, _) =>
        {
            if (Studio is not { } studio) return;
            CameraBox.Attach(studio, studio);
            studio.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(StudioAppViewModel.Project)) SyncCamera(); };
            BuildLabels();
        };
    }

    public SceneViewport Scene => Viewport;
    /// <summary>The second picture, while it is open.</summary>
    public SceneViewport? SecondScene => _second;

    /// <summary>Opens or closes a second picture of the same scene with its own camera and renderer.</summary>
    private void ToggleSecondView(object? sender, RoutedEventArgs e)
    {
        bool open = SecondButton.IsChecked == true && Studio != null;
        SecondPicture.IsVisible = open;
        Pictures.ColumnDefinitions[1].Width = open ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        if (!open) { CloseSecondView(); return; }
        var source = new SecondView(Studio!);
        _second = new SceneViewport { Source = source };
        SecondHost.Children.Add(_second);
        SecondCameraBox.Attach(Studio!, source);
        Studio!.SelectCamera(ViewportCameraKind.Top, source.Camera);
        _second.CameraChanged += SecondCameraBox.Sync;
        SecondCameraBox.Sync();
    }

    public void CloseSecondView()
    {
        SecondHost.Children.Clear();
        _second?.Dispose();
        _second = null;
    }

    /// <summary>Lets the picture fill the view; the timeline then lies over its lower edge.</summary>
    public void FillWithPicture(bool fill)
    {
        Grid.SetRowSpan(Pictures, fill ? 2 : 1);
        TimelineBar.Opacity = fill ? 0.85 : 1;
    }

    /// <summary>Frame rate and resolution over the picture, used while the status bar is hidden. Null hides it.</summary>
    public void ShowPerformance(string? text)
    {
        PerformanceHud.IsVisible = text != null;
        PerformanceText.Text = text;
    }
    private StudioAppViewModel? Studio => DataContext as StudioAppViewModel;

    private void BuildLabels()
    {
        SyncCamera();
        LayerList.Children.Clear();
        foreach (var layer in Enum.GetValues<ViewportLayers>())
        {
            if (Studio is not { } studio || !System.Numerics.BitOperations.IsPow2((uint)layer) || !ViewportLayers.Selectable.HasFlag(layer)) continue;
            var box = new CheckBox { Content = Localizer.Instance[$"layer.{layer}"], IsChecked = studio.Layers.HasFlag(layer) };
            box.IsCheckedChanged += (_, _) => studio.Layers = box.IsChecked == true ? studio.Layers | layer : studio.Layers & ~layer;
            LayerList.Children.Add(box);
        }
    }

    private void SyncCamera()
    {
        CameraBox.Sync();
        SecondCameraBox.Sync();
        OrthoButton.IsChecked = Studio?.Camera.Orthographic;
    }

    public void SelectCamera(int index)
    {
        if (Studio is not { } studio || index >= studio.Cameras.Count) return;
        studio.SelectCamera(studio.Cameras[index]);
        SyncCamera();
    }

    public void FocusVehicle(object? sender, RoutedEventArgs? e) => SelectCamera(0);

    private void ToggleOrthographic(object? sender, RoutedEventArgs e) { if (Studio is { } studio) studio.Camera.Orthographic = OrthoButton.IsChecked == true; }
}
