using Avalonia;
using Avalonia.Layout;
using WinProvision.Providers.Provisioning.Profile;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>
/// Barra de tarefas. Nos seletores o índice 0 é "não alterar"; a prévia mostra então o padrão do Windows 11.
/// </summary>
public sealed partial class ProvisioningViewModel
{
    private TaskbarSection? Bar => SelectedProfile.Profile.Appearance.Taskbar;

    /// <summary>0 não alterar, 1 esquerda, 2 centro.</summary>
    public int AlignmentIndex
    {
        get => Bar?.Alignment is { } alignment ? (int)alignment + 1 : 0;
        set => SetTaskbar(value, AlignmentIndex, bar => bar.Alignment = value == 0 ? null : (TaskbarAlignment)(value - 1));
    }

    /// <summary>0 não alterar; depois a ordem de <see cref="TaskbarSearch"/>.</summary>
    public int SearchIndex
    {
        get => Bar?.Search is { } search ? (int)search + 1 : 0;
        set => SetTaskbar(value, SearchIndex, bar => bar.Search = value == 0 ? null : (TaskbarSearch)(value - 1));
    }

    /// <summary>0 não alterar, 1 mostrar, 2 ocultar.</summary>
    public int TaskViewIndex
    {
        get => Index(Bar?.ShowTaskView);
        set => SetTaskbar(value, TaskViewIndex, bar => bar.ShowTaskView = Choice(value));
    }

    public int WidgetsIndex
    {
        get => Index(Bar?.ShowWidgets);
        set => SetTaskbar(value, WidgetsIndex, bar => bar.ShowWidgets = Choice(value));
    }

    public int SecondsIndex
    {
        get => Index(Bar?.ShowClockSeconds);
        set => SetTaskbar(value, SecondsIndex, bar => bar.ShowClockSeconds = Choice(value));
    }

    /// <summary>0 não alterar, 1 ativado, 2 desativado.</summary>
    public int AutoHideIndex
    {
        get => Index(Bar?.AutoHide);
        set => SetTaskbar(value, AutoHideIndex, bar => bar.AutoHide = Choice(value));
    }

    // Chaves da etapa Personalização: sem valor no perfil elas mostram o padrão do Windows 11; ao mexer, o perfil grava a escolha.

    public bool TaskViewVisible
    {
        get => Bar?.ShowTaskView ?? true;
        set => SetTaskbar(value ? 1 : 2, TaskViewIndex, bar => bar.ShowTaskView = value);
    }

    public bool WidgetsVisible
    {
        get => Bar?.ShowWidgets ?? true;
        set => SetTaskbar(value ? 1 : 2, WidgetsIndex, bar => bar.ShowWidgets = value);
    }

    public bool ClockSecondsVisible
    {
        get => Bar?.ShowClockSeconds ?? false;
        set => SetTaskbar(value ? 1 : 2, SecondsIndex, bar => bar.ShowClockSeconds = value);
    }

    public bool AutoHideOn
    {
        get => Bar?.AutoHide ?? false;
        set => SetTaskbar(value ? 1 : 2, AutoHideIndex, bar => bar.AutoHide = value);
    }

    // ---- Prévia ----

    public HorizontalAlignment TaskbarAlignmentPreview =>
        Bar?.Alignment == TaskbarAlignment.Left ? HorizontalAlignment.Left : HorizontalAlignment.Center;

    // Com os ícones à esquerda, o Windows leva os widgets para perto da bandeja.
    public HorizontalAlignment WidgetsAlignment =>
        Bar?.Alignment == TaskbarAlignment.Left ? HorizontalAlignment.Right : HorizontalAlignment.Left;

    public Thickness WidgetsMargin => Bar?.Alignment == TaskbarAlignment.Left ? new(0, 0, 120, 0) : new(6, 0, 0, 0);

    public bool ShowPreviewWidgets => Bar?.ShowWidgets != false;

    public bool ShowPreviewTaskView => Bar?.ShowTaskView != false;

    public bool IsSearchIcon => Bar?.Search == TaskbarSearch.Icon;

    public bool IsSearchBox => Bar?.Search == TaskbarSearch.Box;

    public bool IsSearchPill => Bar?.Search is null or TaskbarSearch.IconAndLabel;

    public string ClockText => Bar?.ShowClockSeconds == true ? "12:00:00" : "12:00";

    /// <summary>Oculta, a barra deixa só a borda visível.</summary>
    public Thickness TaskbarMargin => Bar?.AutoHide == true ? new(0, 0, 0, -22) : default;

    private static int Index(bool? value) => value switch { true => 1, false => 2, null => 0 };

    private static bool? Choice(int index) => index switch { 1 => true, 2 => false, _ => null };

    private void SetTaskbar(int value, int current, Action<TaskbarSection> change)
    {
        // O ComboBox passa por -1 enquanto é montado.
        if (value < 0 || value == current)
            return;

        var bar = SelectedProfile.Profile.Appearance.Taskbar ??= new TaskbarSection();
        change(bar);
        if (bar is
            {
                Alignment: null, Search: null, ShowTaskView: null, ShowWidgets: null, ShowClockSeconds: null, AutoHide: null,
                ShowEndTask: null,
            })
            SelectedProfile.Profile.Appearance.Taskbar = null;
        Edited();
        RaiseAppearance();
    }
}
