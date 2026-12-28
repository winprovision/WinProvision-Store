using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace WinProvision.PeUi;

public partial class App : Application
{
    public static Func<ShellViewModel>? ShellFactory;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && ShellFactory is not null)
        {
            desktop.MainWindow = new Views.ShellWindow
            {
                DataContext = ShellFactory(),
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
