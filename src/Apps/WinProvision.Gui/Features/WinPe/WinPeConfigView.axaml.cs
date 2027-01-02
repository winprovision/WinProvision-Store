using Avalonia.Controls;

namespace WinProvision.Gui.Features.WinPe;

/// <summary>Aba WinPE: ambiente ADK, modo, imagem/localidade, disco, rede, $OEM$/drivers/MSU, FFU, proteções e opções do WinPE.</summary>
public partial class WinPeConfigView : UserControl
{
    public WinPeConfigView()
    {
        InitializeComponent();
        var list = this.FindControl<ListBox>("SectionList")!;
        var host = this.FindControl<Panel>("SectionHost")!;
        list.SelectionChanged += (_, e) =>
        {
            // Os combos das seções disparam o mesmo evento; só a lista troca de seção.
            if (e.Source != list)
                return;

            for (var i = 0; i < host.Children.Count; i++)
                host.Children[i].IsVisible = i == list.SelectedIndex;
        };
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not WinPeViewModel model)
                return;

            // Sem o ADK, a primeira coisa a fazer está na seção dele.
            model.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(WinPeViewModel.CanShowInstallAction) && model.CanShowInstallAction)
                    list.SelectedIndex = 0;
            };
        };
    }
}
