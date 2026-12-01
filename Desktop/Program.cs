using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace Nexus.Desktop;

internal class Program
{
    [STAThread]
    static int Main(string[] args) => AppBuilder.Configure<ManagerApp>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
}
internal sealed class ManagerApp : Application
{
    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentTheme());
    }
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) {
            bool smoke = desktop.Args?.Contains("--smoke-test") == true;
            var window = new MainWindow(smoke);
            desktop.MainWindow = window;
            if (smoke) window.Opened += (_,_) => DispatcherTimer.RunOnce(() => desktop.Shutdown(window.IsVisible && window.Bounds.Width > 500 ? 0 : 1),TimeSpan.FromMilliseconds(850));
        }
        base.OnFrameworkInitializationCompleted();
    }
}
