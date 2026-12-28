using Avalonia.Controls;
using Avalonia.Interactivity;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.ViewModels;
using Hydronom.Studio.Client.Visualization;
using Hydronom.Studio.Controls;

namespace Hydronom.Studio.Views;

public sealed partial class SimulationView : UserControl
{
    private static readonly ViewportCameraKind[] Cameras =
        [ViewportCameraKind.Orbit, ViewportCameraKind.Follow, ViewportCameraKind.Free, ViewportCameraKind.Top, ViewportCameraKind.Onboard];

    private bool _syncing;

    public SimulationView()
    {
        InitializeComponent();
        Viewport.CameraChanged += SyncCamera;
        Localizer.Instance.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Localizer.Language)) BuildLabels(); };
        DataContextChanged += (_, _) =>
        {
            if (Studio is not { } studio) return;
            Viewport.Layers = (ViewportLayers)studio.Preferences.Layers;
            studio.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(StudioAppViewModel.Project)) SyncCamera(); };
            BuildLabels();
        };
    }

    public SceneViewport Scene => Viewport;

    /// <summary>Lets the picture fill the view; the timeline then lies over its lower edge.</summary>
    public void FillWithPicture(bool fill)
    {
        Grid.SetRowSpan(Viewport, fill ? 2 : 1);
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
        _syncing = true;
        CameraBox.ItemsSource = Cameras.Select(k => Localizer.Instance[$"camera.{k}"]).ToArray();
        _syncing = false;
        SyncCamera();
        LayerList.Children.Clear();
        foreach (var layer in Enum.GetValues<ViewportLayers>())
        {
            if (layer == ViewportLayers.None || !System.Numerics.BitOperations.IsPow2((uint)layer)) continue;
            var box = new CheckBox { Content = Localizer.Instance[$"layer.{layer}"], IsChecked = Viewport.Layers.HasFlag(layer) };
            box.IsCheckedChanged += (_, _) =>
            {
                Viewport.Layers = box.IsChecked == true ? Viewport.Layers | layer : Viewport.Layers & ~layer;
                if (Studio is { } studio) studio.Preferences = studio.Preferences with { Layers = (uint)Viewport.Layers };
            };
            LayerList.Children.Add(box);
        }
    }

    private void SyncCamera()
    {
        if (Studio is not { } studio) return;
        _syncing = true;
        CameraBox.SelectedIndex = Array.IndexOf(Cameras, studio.Camera.Kind);
        OrthoButton.IsChecked = studio.Camera.Orthographic;
        _syncing = false;
    }

    private void CameraSelected(object? sender, SelectionChangedEventArgs e) { if (!_syncing && CameraBox.SelectedIndex >= 0) SelectCamera(CameraBox.SelectedIndex); }

    public void SelectCamera(int index)
    {
        if (Studio is not { } studio || index >= Cameras.Length) return;
        studio.SelectCamera(Cameras[index]);
        SyncCamera();
    }

    public void FocusVehicle(object? sender, RoutedEventArgs? e) => SelectCamera(0);

    private void ToggleOrthographic(object? sender, RoutedEventArgs e) { if (Studio is { } studio) studio.Camera.Orthographic = OrthoButton.IsChecked == true; }
}
