using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace Hydronom.Studio;

public sealed partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Hydronom.Studio.Client.Fleet.StudioStart start;
            try { start = Hydronom.Studio.Client.Fleet.StudioStart.Parse(desktop.Args ?? []); }
            catch (ArgumentException e) { System.Console.Error.WriteLine(e.Message); System.Environment.Exit(2); return; }
            var window = new MainWindow();
            desktop.MainWindow = window;
            // The window opens before the message loop runs. A refused plan is known at once, and closing at that moment would crash the start.
            window.Opened += async (_, _) => { if (await window.BeginAsync(start) is { } code) Dispatcher.UIThread.Post(() => desktop.Shutdown(code)); };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
