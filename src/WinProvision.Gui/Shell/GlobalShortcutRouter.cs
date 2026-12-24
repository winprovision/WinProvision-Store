using Avalonia.Input;

namespace WinProvision.Gui.Shell;

/// <summary>Ações globais de teclado resolvidas pelo roteador do shell (BLOCO-378).</summary>
public enum GlobalShortcutAction
{
    None,
    FocusSearch,
    ReloadPage,
    NavigateBack,
    OpenSettings,
    NavigateDiscover,
    NavigateUpdates,
    NavigateInstalled,
    NavigateBundles,
    NavigateProvisioning,
    CloseOverlay,
}

/// <summary>
/// Resolve atalhos globais de teclado da janela principal sem reflexão dinâmica e de forma testável sem UI.
/// </summary>
public static class GlobalShortcutRouter
{
    public static GlobalShortcutAction Resolve(
        Key key,
        KeyModifiers modifiers,
        bool textInputFocused,
        bool hasActiveModal)
    {
        if (hasActiveModal)
            return GlobalShortcutAction.None;

        var ctrl = modifiers.HasFlag(KeyModifiers.Control);
        var alt = modifiers.HasFlag(KeyModifiers.Alt);
        var shift = modifiers.HasFlag(KeyModifiers.Shift);

        if (ctrl && !alt && key == Key.F)
            return GlobalShortcutAction.FocusSearch;

        if (ctrl && !alt && !shift)
        {
            return key switch
            {
                Key.OemComma => GlobalShortcutAction.OpenSettings,
                Key.D1 => GlobalShortcutAction.NavigateDiscover,
                Key.D2 => GlobalShortcutAction.NavigateUpdates,
                Key.D3 => GlobalShortcutAction.NavigateInstalled,
                Key.D4 => GlobalShortcutAction.NavigateBundles,
                Key.D5 => GlobalShortcutAction.NavigateProvisioning,
                Key.R => textInputFocused ? GlobalShortcutAction.None : GlobalShortcutAction.ReloadPage,
                _ => GlobalShortcutAction.None,
            };
        }

        if (!textInputFocused)
        {
            if (key == Key.F5 && !ctrl && !alt && !shift)
                return GlobalShortcutAction.ReloadPage;

            if (key == Key.Left && alt && !ctrl)
                return GlobalShortcutAction.NavigateBack;

            if (key == Key.Escape && !ctrl && !alt && !shift)
                return GlobalShortcutAction.CloseOverlay;
        }

        return GlobalShortcutAction.None;
    }
}
