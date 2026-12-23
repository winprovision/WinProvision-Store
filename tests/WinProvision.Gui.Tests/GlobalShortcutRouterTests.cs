using Avalonia.Input;
using WinProvision.Gui.Shell;
using Xunit;

namespace WinProvision.Gui.Tests;

/// <summary>BLOCO-378: resolução pura dos atalhos globais de teclado do shell.</summary>
public sealed class GlobalShortcutRouterTests
{
    [Theory]
    [InlineData(Key.F, KeyModifiers.Control, false, GlobalShortcutAction.FocusSearch)]
    [InlineData(Key.F, KeyModifiers.Control, true, GlobalShortcutAction.FocusSearch)]
    [InlineData(Key.F, KeyModifiers.Control | KeyModifiers.Shift, false, GlobalShortcutAction.FocusSearch)]
    [InlineData(Key.OemComma, KeyModifiers.Control, false, GlobalShortcutAction.OpenSettings)]
    [InlineData(Key.OemComma, KeyModifiers.Control, true, GlobalShortcutAction.OpenSettings)]
    [InlineData(Key.D1, KeyModifiers.Control, false, GlobalShortcutAction.NavigateDiscover)]
    [InlineData(Key.D2, KeyModifiers.Control, false, GlobalShortcutAction.NavigateUpdates)]
    [InlineData(Key.D3, KeyModifiers.Control, false, GlobalShortcutAction.NavigateInstalled)]
    [InlineData(Key.D4, KeyModifiers.Control, false, GlobalShortcutAction.NavigateBundles)]
    [InlineData(Key.D5, KeyModifiers.Control, false, GlobalShortcutAction.NavigateProvisioning)]
    [InlineData(Key.F5, KeyModifiers.None, false, GlobalShortcutAction.ReloadPage)]
    [InlineData(Key.R, KeyModifiers.Control, false, GlobalShortcutAction.ReloadPage)]
    [InlineData(Key.Left, KeyModifiers.Alt, false, GlobalShortcutAction.NavigateBack)]
    [InlineData(Key.Left, KeyModifiers.Alt | KeyModifiers.Shift, false, GlobalShortcutAction.NavigateBack)]
    [InlineData(Key.Escape, KeyModifiers.None, false, GlobalShortcutAction.CloseOverlay)]
    public void ResolveMapsSupportedShortcuts(
        Key key,
        KeyModifiers modifiers,
        bool textInputFocused,
        GlobalShortcutAction expected)
    {
        var action = GlobalShortcutRouter.Resolve(key, modifiers, textInputFocused, hasActiveModal: false);

        Assert.Equal(expected, action);
    }

    [Theory]
    [InlineData(Key.F5, KeyModifiers.None)]
    [InlineData(Key.R, KeyModifiers.Control)]
    [InlineData(Key.Left, KeyModifiers.Alt)]
    [InlineData(Key.Escape, KeyModifiers.None)]
    public void ResolveSuppressesNavigationReloadAndEscapeWhileTyping(Key key, KeyModifiers modifiers)
    {
        var action = GlobalShortcutRouter.Resolve(key, modifiers, textInputFocused: true, hasActiveModal: false);

        Assert.Equal(GlobalShortcutAction.None, action);
    }

    [Theory]
    [InlineData(Key.F, KeyModifiers.Control)]
    [InlineData(Key.OemComma, KeyModifiers.Control)]
    [InlineData(Key.D1, KeyModifiers.Control)]
    [InlineData(Key.D2, KeyModifiers.Control)]
    [InlineData(Key.D3, KeyModifiers.Control)]
    [InlineData(Key.D4, KeyModifiers.Control)]
    [InlineData(Key.D5, KeyModifiers.Control)]
    [InlineData(Key.F5, KeyModifiers.None)]
    [InlineData(Key.R, KeyModifiers.Control)]
    [InlineData(Key.Left, KeyModifiers.Alt)]
    [InlineData(Key.Escape, KeyModifiers.None)]
    public void ResolveSuppressesAllShortcutsWhenModalIsActive(Key key, KeyModifiers modifiers)
    {
        Assert.Equal(GlobalShortcutAction.None, GlobalShortcutRouter.Resolve(key, modifiers, textInputFocused: false, hasActiveModal: true));
        Assert.Equal(GlobalShortcutAction.None, GlobalShortcutRouter.Resolve(key, modifiers, textInputFocused: true, hasActiveModal: true));
    }

    [Theory]
    [InlineData(Key.F, KeyModifiers.Control | KeyModifiers.Alt)]
    [InlineData(Key.OemComma, KeyModifiers.Control | KeyModifiers.Alt)]
    [InlineData(Key.OemComma, KeyModifiers.Control | KeyModifiers.Shift)]
    [InlineData(Key.D1, KeyModifiers.Control | KeyModifiers.Shift)]
    [InlineData(Key.D2, KeyModifiers.Control | KeyModifiers.Alt)]
    [InlineData(Key.D5, KeyModifiers.Control | KeyModifiers.Shift)]
    [InlineData(Key.F5, KeyModifiers.Shift)]
    [InlineData(Key.F5, KeyModifiers.Control)]
    [InlineData(Key.F5, KeyModifiers.Alt)]
    [InlineData(Key.R, KeyModifiers.Control | KeyModifiers.Shift)]
    [InlineData(Key.R, KeyModifiers.Control | KeyModifiers.Alt)]
    [InlineData(Key.Left, KeyModifiers.Control | KeyModifiers.Alt)]
    [InlineData(Key.Escape, KeyModifiers.Shift)]
    [InlineData(Key.Escape, KeyModifiers.Control)]
    [InlineData(Key.Escape, KeyModifiers.Alt)]
    [InlineData(Key.D6, KeyModifiers.Control)]
    [InlineData(Key.A, KeyModifiers.None)]
    public void ResolveIgnoresInvalidModifierCombinationsAndUnmappedKeys(Key key, KeyModifiers modifiers)
    {
        var action = GlobalShortcutRouter.Resolve(key, modifiers, textInputFocused: false, hasActiveModal: false);

        Assert.Equal(GlobalShortcutAction.None, action);
    }
}
