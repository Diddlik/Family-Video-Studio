using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace FamilyVideoStudio.Desktop;

public partial class App : Application
{
    public static string? ProjectsDirectoryOverride { get; set; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow(ProjectsDirectoryOverride);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
