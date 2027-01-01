using System.Globalization;
using System.Security;
using Microsoft.Win32;
using WinProvision.Contracts.Operations;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Core.Storage;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>Barra de tarefas do usuário atual. Campos ausentes não são tocados.</summary>
public sealed class TaskbarApplier(
    IRegistryService registry,
    IDesktopShell desktop,
    IProcessRunner? processes = null,
    IElevationService? elevation = null)
{
    public const string AdvancedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    public const string SearchKey = @"Software\Microsoft\Windows\CurrentVersion\Search";
    public const string DshPolicyKey = @"SOFTWARE\Policies\Microsoft\Dsh";
    public const string AllowNewsAndInterestsValue = "AllowNewsAndInterests";

    private static readonly TimeSpan PolicyTimeout = TimeSpan.FromMinutes(1);

    public OperationResult Apply(TaskbarSection taskbar) => ApplyAsync(taskbar).GetAwaiter().GetResult();

    public async Task<OperationResult> ApplyAsync(TaskbarSection taskbar, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(taskbar);
        OperationResult autoHide = OperationResult.Ok();
        var outer = RegistryWrites.Guard("Barra de tarefas", () =>
        {
            foreach (var (key, name, value) in Values(taskbar))
                Set(key, name, value);
            autoHide = taskbar.AutoHide is { } hide ? desktop.SetTaskbarAutoHide(hide) : OperationResult.Ok();
            return OperationResult.Ok();
        });

        if (!outer.IsSuccess)
            return outer;

        // Por último: versões recentes do Windows protegem TaskbarDa (UCPD) e a recusa não pode impedir os demais.
        OperationResult widgets = OperationResult.Ok();
        if (taskbar.ShowWidgets is { } show)
            widgets = await ApplyWidgetsAsync(show, cancellationToken).ConfigureAwait(false);

        desktop.NotifyTaskbarChanged();
        return autoHide.IsSuccess ? widgets : autoHide;
    }

    /// <summary>Valores do registro do usuário, sem Widgets (chave protegida) e sem o ocultar automático (API).</summary>
    internal static IReadOnlyList<(string Key, string Name, int Value)> Values(TaskbarSection taskbar)
    {
        var values = new List<(string, string, int)>();
        if (taskbar.Alignment is { } alignment)
            values.Add((AdvancedKey, "TaskbarAl", alignment == TaskbarAlignment.Center ? 1 : 0));
        if (taskbar.Search is { } search)
            values.Add((SearchKey, "SearchboxTaskbarMode", (int)search));
        if (taskbar.ShowTaskView is { } taskView)
            values.Add((AdvancedKey, "ShowTaskViewButton", taskView ? 1 : 0));
        if (taskbar.ShowClockSeconds is { } seconds)
            values.Add((AdvancedKey, "ShowSecondsInSystemClock", seconds ? 1 : 0));
        if (taskbar.ShowEndTask is { } endTask)
            values.Add((AdvancedKey + @"\TaskbarDeveloperSettings", "TaskbarEndTask", endTask ? 1 : 0));
        return values;
    }

    /// <summary>Falso quando a seção só tem o que é tratado fora daqui (ícones fixados).</summary>
    internal static bool HasSettings(TaskbarSection taskbar) =>
        Values(taskbar).Count > 0 || taskbar.ShowWidgets is not null || taskbar.AutoHide is not null;

    private async Task<OperationResult> ApplyWidgetsAsync(bool show, CancellationToken cancellationToken)
    {
        var target = show ? 1 : 0;
        try
        {
            Set(AdvancedKey, "TaskbarDa", target);
            return OperationResult.Ok();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            return await ApplyWidgetsPolicyAsync(target, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            return OperationResult.Fail(OperationErrorCode.RegistryError, $"Widgets: {ex.Message}");
        }
    }

    /// <summary>
    /// Fallback oficial da Microsoft (Policy CSP NewsAndInterests/AllowNewsAndInterests):
    /// HKLM\SOFTWARE\Policies\Microsoft\Dsh\AllowNewsAndInterests.
    /// </summary>
    private async Task<OperationResult> ApplyWidgetsPolicyAsync(int target, CancellationToken cancellationToken)
    {
        var targetText = target.ToString(CultureInfo.InvariantCulture);
        if (registry.GetString(RegistryHive.LocalMachine, DshPolicyKey, AllowNewsAndInterestsValue) == targetText)
            return OperationResult.Ok();

        try
        {
            registry.SetDWord(RegistryHive.LocalMachine, DshPolicyKey, AllowNewsAndInterestsValue, target);
            return OperationResult.Ok();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            if (processes is not null && elevation is not null)
            {
                var regExe = Path.Combine(Environment.SystemDirectory, "reg.exe");
                string[] args = ["add", @"HKLM\" + DshPolicyKey, "/v", AllowNewsAndInterestsValue, "/t", "REG_DWORD", "/d", targetText, "/f"];
                var prepared = await elevation.PrepareAsync(regExe, args, cancellationToken).ConfigureAwait(false);
                if (prepared.Value is { } command)
                {
                    var run = await processes.RunAsync(
                        new(command.FileName, command.Arguments, Timeout: PolicyTimeout, CloseStandardInput: true),
                        cancellationToken).ConfigureAwait(false);
                    if (run.ExitCode == 0 && !run.TimedOut)
                        return OperationResult.Ok();

                    return new OperationResult(
                        OperationStatus.PartialSuccess,
                        Message: "Widgets protegido pelo Windows nesta compilação; desative pelo autounattend.xml ou nas Configurações da barra de tarefas.");
                }
            }

            return new OperationResult(
                OperationStatus.PartialSuccess,
                Message: "Widgets protegido pelo Windows; execute como administrador para aplicar a política oficial.");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            return new OperationResult(
                OperationStatus.PartialSuccess,
                Message: $"Widgets protegido pelo Windows: {ex.Message}");
        }
    }

    private void Set(string key, string name, int value) => registry.SetDWord(RegistryWrites.Hive, key, name, value);
}
