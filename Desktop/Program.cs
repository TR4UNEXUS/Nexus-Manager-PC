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
    static int Main(string[] args)
    {
        if(args is ["--check-volume",var path]){
            var volume=Volume.Select(path);volume.Check();Console.WriteLine($"{volume.Format}  {volume.Capacity} bytes");
            try { Volume.Select(Path.Combine(volume.Root,"not-a-volume"));return 1; } catch(IOException){return 0;}
        }
        return AppBuilder.Configure<ManagerApp>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }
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
            if (smoke) window.Opened += (_,_) => DispatcherTimer.RunOnce(() => desktop.Shutdown(window.CheckWindow()),TimeSpan.FromMilliseconds(850));
        }
        base.OnFrameworkInitializationCompleted();
    }
}
