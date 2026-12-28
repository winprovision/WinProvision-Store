using CommunityToolkit.Mvvm.ComponentModel;
using WinProvision.Contracts.WinPe;

namespace WinProvision.Gui.Features.WinPe;

/// <summary>Item de seleção para listas suspensas com valor tipado (compatível com NativeAOT e bindings compilados).</summary>
public sealed record WinPeChoice<T>(T Value, string Label) where T : notnull
{
    public override string ToString() => Label;
}

/// <summary>Erro ou aviso exibido na validação da configuração WinPE.</summary>
public sealed record WinPeValidationMessage(string Code, string Message);

/// <summary>Componente opcional do WinPE (<c>WinPE_OCs</c>) exibido na lista de seleção.</summary>
public sealed partial class WinPeOptionalComponentItem : ObservableObject
{
    private readonly Action<WinPeOptionalComponentItem, bool> _onToggled;
    private bool _suppressNotification;

    public WinPeOptionalComponentItem(
        WinPeOptionalComponent component,
        bool isSelected,
        Action<WinPeOptionalComponentItem, bool> onToggled)
    {
        Component = component ?? throw new ArgumentNullException(nameof(component));
        _isSelected = isSelected;
        _onToggled = onToggled ?? throw new ArgumentNullException(nameof(onToggled));
        DependenciesText = component.Dependencies.Count == 0
            ? string.Empty
            : string.Join(", ", component.Dependencies);
    }

    public WinPeOptionalComponent Component { get; }

    public string Id => Component.Id;

    public string Description => Component.Description;

    public IReadOnlyList<string> Dependencies => Component.Dependencies;

    public string DependenciesText { get; }

    public bool HasDependencies => Dependencies.Count > 0;

    [ObservableProperty]
    private bool _isSelected;

    partial void OnIsSelectedChanged(bool value)
    {
        if (!_suppressNotification)
            _onToggled(this, value);
    }

    /// <summary>Atualiza o estado marcado sem disparar a cascata de dependências.</summary>
    public void SetSelectedSilently(bool selected)
    {
        if (_isSelected == selected)
            return;

        _suppressNotification = true;
        try
        {
            IsSelected = selected;
        }
        finally
        {
            _suppressNotification = false;
        }
    }
}
