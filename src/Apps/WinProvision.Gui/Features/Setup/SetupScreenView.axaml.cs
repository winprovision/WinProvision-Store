using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace WinProvision.Gui.Features.Setup;

public partial class SetupScreenView : UserControl
{
    private SetupItem? _visible;

    public SetupScreenView()
    {
        AvaloniaXamlLoader.Load(this);
        DataContextChanged += (_, _) =>
        {
            if (DataContext is SetupScreenViewModel model)
                model.PropertyChanged += (_, _) => KeepCurrentVisible(model);
        };
    }

    /// <summary>Com muitos itens, a lista acompanha o que está em andamento.</summary>
    private void KeepCurrentVisible(SetupScreenViewModel model)
    {
        if (model.Current is not { } current || ReferenceEquals(current, _visible))
            return;

        _visible = current;
        Dispatcher.UIThread.Post(() =>
        {
            var cards = this.FindControl<ScrollViewer>("Cards")?.Content as ItemsControl;
            cards?.ContainerFromItem(current)?.BringIntoView();
        }, DispatcherPriority.Background);
    }
}
