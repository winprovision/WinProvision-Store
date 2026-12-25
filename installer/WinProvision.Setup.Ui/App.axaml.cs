using Avalonia;
using Avalonia.Markup.Xaml;

namespace WinProvision.Setup.Ui;

public sealed partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);
}
