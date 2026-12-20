using WinProvision.Contracts.Operations;
using WinProvision.Core.Storage;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>Barra de tarefas do usuário atual. Campos ausentes não são tocados.</summary>
public sealed class TaskbarApplier(IRegistryService registry, IDesktopShell desktop)
{
    public const string AdvancedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    public const string SearchKey = @"Software\Microsoft\Windows\CurrentVersion\Search";

    public OperationResult Apply(TaskbarSection taskbar)
    {
        ArgumentNullException.ThrowIfNull(taskbar);
        return RegistryWrites.Guard("Barra de tarefas", () =>
        {
            if (taskbar.Alignment is { } alignment)
                Set(AdvancedKey, "TaskbarAl", alignment == TaskbarAlignment.Center ? 1 : 0);
            if (taskbar.Search is { } search)
                Set(SearchKey, "SearchboxTaskbarMode", (int)search);
            if (taskbar.ShowTaskView is { } taskView)
                Set(AdvancedKey, "ShowTaskViewButton", taskView ? 1 : 0);
            if (taskbar.ShowClockSeconds is { } seconds)
                Set(AdvancedKey, "ShowSecondsInSystemClock", seconds ? 1 : 0);
            var autoHide = taskbar.AutoHide is { } hide ? desktop.SetTaskbarAutoHide(hide) : OperationResult.Ok();

            // Por último: versões recentes do Windows protegem este valor e a recusa não pode impedir os demais.
            var widgets = taskbar.ShowWidgets is { } show
                ? RegistryWrites.Guard("Widgets (protegido pelo Windows)", () =>
                {
                    Set(AdvancedKey, "TaskbarDa", show ? 1 : 0);
                    return OperationResult.Ok();
                })
                : OperationResult.Ok();

            desktop.NotifyTaskbarChanged();
            return autoHide.IsSuccess ? widgets : autoHide;
        });
    }

    private void Set(string key, string name, int value) => registry.SetDWord(RegistryWrites.Hive, key, name, value);
}
