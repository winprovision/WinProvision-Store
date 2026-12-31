using System.Diagnostics;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Provisioning;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>
/// Aplica um perfil na ordem: validação → tema → barra de tarefas → papel de parede → política de bloqueio → sistema → recursos avançados
/// → tela de bloqueio → aparência e sistema restantes (<see cref="ProfileChanges"/>) → ajustes do catálogo → remoção de aplicativos. Cada ajuste e cada aplicativo é uma etapa.
/// Uma etapa que falha não impede as demais, exceto a validação. Com <c>dryRun</c> só descreve o que faria.
/// Com <c>applyToNewUsers</c>, os ajustes de usuário também vão para o perfil Default (etapas <c>newUsers:*</c>).
/// </summary>
public sealed class ProvisioningRunner(
    ThemeApplier theme,
    TaskbarApplier taskbar,
    SystemSettingsApplier settings,
    WallpaperApplier wallpaper,
    WallpaperLockPolicy wallpaperLock,
    TerminalSettingsApplier terminal,
    AdvancedFeaturesApplier advanced,
    ProvisioningLog? log = null,
    IDesktopShell? desktop = null,
    MachineSettingsApplier? machine = null,
    WindowsChangesApplier? windows = null,
    LockScreenImageApplier? lockImage = null,
    ElevationGate? gate = null,
    NewUsersApplier? newUsers = null)
{
    private readonly ProvisioningLog _log = log ?? ProvisioningLog.Default;

    private const string AlreadyDone = "já processado anteriormente.";
    private const string OtherAccount = "não aplicado: o administrador é outra conta; aplique pela conta do usuário.";

    /// <summary>Repetir só adianta quando a causa pode passar sozinha; uma recusa do UAC nunca é pedida de novo.</summary>
    public static bool IsWorthRetrying(OperationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return !result.IsSuccess
            && result.Status is not (OperationStatus.NeedsReboot or OperationStatus.RequiresElevation or OperationStatus.Cancelled)
            && result.ErrorCode is not (OperationErrorCode.ElevationRequired or OperationErrorCode.InvalidArgument
                or OperationErrorCode.NotSupported or OperationErrorCode.HashMismatch or OperationErrorCode.Cancelled);
    }

    /// <summary>Cancelar interrompe na etapa atual e lança <see cref="OperationCanceledException"/>; o que já foi aplicado permanece.</summary>
    public Task<ProvisioningReport> RunAsync(
        LoadedProfile loaded,
        bool dryRun = false,
        bool applyToNewUsers = false,
        CancellationToken cancellationToken = default) =>
        RunAsync(loaded, new ProvisioningRunHooks(), dryRun, applyToNewUsers, cancellationToken);

    public async Task<ProvisioningReport> RunAsync(
        LoadedProfile loaded,
        ProvisioningRunHooks hooks,
        bool dryRun,
        bool applyToNewUsers,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loaded);
        ArgumentNullException.ThrowIfNull(hooks);
        gate?.Reset();
        try
        {
            return await RunCoreAsync(loaded, hooks, dryRun, applyToNewUsers, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // O tema e a barra de tarefas podem já ter mudado.
            if (!dryRun)
                RefreshShell();
            _log.Write(ProvisioningHistory.Cancel);
            throw;
        }
    }

    private void RefreshShell()
    {
        if (desktop is null)
            return;

        try
        {
            desktop.RefreshExplorer();
            _log.Write("shell: notificação suave de atualização enviada ao Explorador.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.Write($"shell: falha ao notificar atualização do Explorador - {ex.Message}");
        }
    }

    private async Task<ProvisioningReport> RunCoreAsync(
        LoadedProfile loaded,
        ProvisioningRunHooks hooks,
        bool dryRun,
        bool applyToNewUsers,
        CancellationToken cancellationToken)
    {
        var profile = loaded.Profile;
        var steps = new List<ProvisioningStep>();
        var shellChanged = false;
        _log.Write($"{ProvisioningHistory.Start}{(dryRun ? " (dry-run)" : string.Empty)}: {profile.Metadata?.Name ?? "perfil sem nome"}.");

        var errors = ProvisioningProfileValidator.Validate(profile);
        if (errors.Count > 0)
        {
            Add(steps, "validation", ProvisioningStepStatus.Failed, string.Join(" ", errors), 0);
            hooks.Finished(steps[^1], "validar o perfil");
            _log.Write(ProvisioningHistory.End);
            return new ProvisioningReport(dryRun, steps);
        }

        Add(steps, "validation", ProvisioningStepStatus.Applied, "perfil válido.", 0);

        if (profile.Appearance?.Theme is { } themeSection)
        {
            if (await UserStepAsync("theme", Describe(themeSection), () => Task.FromResult(theme.Apply(themeSection))))
                shellChanged = true;
        }
        else
        {
            Add(steps, "theme", ProvisioningStepStatus.Skipped, "o perfil não define tema.", 0);
        }

        if (profile.Appearance?.Taskbar is { } taskbarSection && TaskbarApplier.HasSettings(taskbarSection))
        {
            if (await UserStepAsync("taskbar", "ajustar a barra de tarefas", () => taskbar.ApplyAsync(taskbarSection, cancellationToken)))
                shellChanged = true;
        }

        var wallpaperFailed = false;
        if (profile.Appearance?.Wallpaper is { Mode: not WallpaperMode.None } section)
        {
            var description = $"{section.Mode} ({section.Fit}), {section.Items.Count} imagem(ns)";
            wallpaperFailed = !await UserStepAsync("wallpaper", description, () => wallpaper.ApplyAsync(section, loaded.Assets, cancellationToken));
        }
        else
        {
            Add(steps, "wallpaper", ProvisioningStepStatus.Skipped, "o perfil não troca o papel de parede.", 0);
        }

        // Sem a seção, a política existente fica como está. Bloquear depois de uma falha prenderia a imagem antiga.
        if (profile.Appearance?.Wallpaper is not { } lockSection)
            Add(steps, "wallpaperLock", ProvisioningStepStatus.Skipped, "o perfil não define papel de parede.", 0);
        else if (wallpaperFailed && lockSection.LockChanges)
            Add(steps, "wallpaperLock", ProvisioningStepStatus.Skipped, "o papel de parede falhou; o bloqueio não foi aplicado.", 0);
        else if (await UserStepAsync("wallpaperLock", lockSection.LockChanges ? "bloquear a troca do papel de parede" : "liberar a troca do papel de parede",
                () => Task.FromResult(wallpaperLock.Apply(lockSection.LockChanges))))
        {
            shellChanged = true;
        }

        var system = profile.System;
        if (system?.Explorer is { } explorer
            && (explorer.ShowFileExtensions is not null || explorer.ShowHiddenFiles is not null || explorer.ShowProtectedFiles is not null
                || explorer.OpenExplorerToThisPc is not null))
        {
            if (await UserStepAsync("explorer", "ajustar o Explorador (vale nas próximas janelas)", () => Task.FromResult(settings.ApplyExplorer(explorer))))
                shellChanged = true;
        }

        if (system?.PowerPlan is { } plan)
            await StepAsync("powerPlan", $"ativar o plano de energia {plan}", () => settings.ApplyPowerPlanAsync(plan, cancellationToken));
        if (system?.Dns is { Preset: { } preset } dns)
            await StepAsync("dns", $"configurar o DNS ({preset})", () => settings.ApplyDnsAsync(dns, cancellationToken));
        if (system?.LongPaths is { } longPaths)
            await StepAsync("longPaths", longPaths ? "habilitar caminhos longos" : "desabilitar caminhos longos",
                () => settings.ApplyLongPathsAsync(longPaths, cancellationToken));
        if (system?.PowerShellExecutionPolicy is not null)
            await UserStepAsync("powershellPolicy", "permitir scripts do PowerShell do usuário (RemoteSigned)",
                () => settings.ApplyExecutionPolicyAsync(cancellationToken));

        if (system?.PowerTimeouts is { } timeouts)
            await MachineStepAsync("powerTimeouts", "ajustar o tempo de tela e suspensão", m => m.ApplyPowerTimeoutsAsync(timeouts, cancellationToken));
        if (system?.Clock is { } clock && (clock.AutomaticTime == true || clock.AutomaticTimeZone == true))
            await MachineStepAsync("clock", "ativar a data e hora automáticas", m => m.ApplyClockAsync(clock, cancellationToken));
        if (system?.Oem is { } oem)
            await MachineStepAsync("oem", "gravar as informações OEM", m => m.ApplyOemAsync(oem, cancellationToken));
        if (system?.ComputerName is { } computerName)
            await MachineStepAsync("computerName", $"renomear o computador para {computerName}",
                m => m.ApplyComputerNameAsync(computerName, cancellationToken));

        if (system?.Terminal is { } terminalSection)
            await UserStepAsync("terminal", "ajustar o Windows Terminal", () => Task.FromResult(terminal.Apply(terminalSection)));

        // Os valores das variáveis não vão para o log.
        foreach (var variable in system?.EnvironmentVariables ?? [])
        {
            var name = $"env:{variable.Scope}:{variable.Name}";
            var description = $"gravar a variável {variable.Name}";
            Task<OperationResult> Apply() => advanced.ApplyVariableAsync(variable, cancellationToken);
            await (variable.Scope == EnvironmentScope.User ? UserStepAsync(name, description, Apply) : StepAsync(name, description, Apply));
        }

        if (system?.FileAssociations is { Count: > 0 } associations)
            await StepAsync("fileAssociations", $"importar {associations.Count} associação(ões) para as novas contas de usuário",
                () => advanced.ApplyAssociationsAsync(associations, cancellationToken));

        foreach (var drive in system?.NetworkDrives ?? [])
            await UserStepAsync($"drive:{drive.Letter}", $"mapear {drive.Letter} para {drive.Path}",
                () => advanced.ApplyDriveAsync(drive, cancellationToken));

        var lockScreen = profile.Appearance?.LockScreen;
        if (lockScreen?.Image is { } image)
            await StepAsync("lockScreenImage", "definir a imagem da tela de bloqueio", () => lockImage is null
                ? Unavailable()
                : lockImage.ApplyAsync(image, loaded.Assets, cancellationToken));
        if (lockScreen?.DisableTips == true)
            await ChangeStepAsync("lockScreenTips", "desligar as dicas e os anúncios da tela de bloqueio", WindowsChanges.LockScreenTips);
        foreach (var setting in ProfileChanges.Build(profile))
        {
            if (await ChangeStepAsync(setting.Name, setting.Description, setting.Change) && setting.Visual)
                shellChanged = true;
        }

        foreach (var id in system?.Tweaks ?? [])
            await ChangeStepAsync($"tweak:{id}", $"aplicar o ajuste {WindowsCatalogs.Tweaks.First(t => t.Id == id).Name}",
                WindowsChanges.Tweak(id));
        foreach (var id in system?.RemovedApps ?? [])
        {
            var app = WindowsCatalogs.Apps.First(a => a.Id == id);
            await ChangeStepAsync($"app:{id}", $"remover {app.Name}", WindowsChanges.Removal(app));
        }

        if (applyToNewUsers)
            await NewUsersStepsAsync();

        if (shellChanged && !dryRun)
            RefreshShell();

        _log.Write(ProvisioningHistory.End);

        return new ProvisioningReport(dryRun, steps);

        static Task<OperationResult> Unavailable() =>
            Task.FromResult(OperationResult.Fail(OperationErrorCode.NotSupported, "este ajuste não está disponível neste host."));

        async Task NewUsersStepsAsync()
        {
            cancellationToken.ThrowIfCancellationRequested();
            var items = NewUsersPlan.Build(profile);
            if (windows?.IsBeforeWindows11 == true)
            {
                items = [.. items.Select(item => item.Windows11Only
                    ? item with { Hive = [], Logon = [], Warning = WindowsChangesApplier.OnlyWindows11 }
                    : item)];
            }

            if (dryRun)
            {
                foreach (var item in items)
                    Add(steps, $"newUsers:{item.Name}", ProvisioningStepStatus.Skipped,
                        $"dry-run: para novos usuários, {item.Description}{(item.Warning is { } w ? $": {w}" : ".")}", 0);
                return;
            }

            // Os itens vão juntos num único script: ou todos já estão feitos, ou todos são refeitos.
            if (items.Count > 0 && items.All(item => hooks.IsDone($"newUsers:{item.Name}")))
            {
                foreach (var item in items)
                {
                    Add(steps, $"newUsers:{item.Name}", ProvisioningStepStatus.Skipped, AlreadyDone, 0);
                    hooks.Finished(steps[^1], $"para novos usuários, {item.Description}");
                }

                return;
            }

            if (items.Count > 0)
                hooks.Starting("aplicar os ajustes para novos usuários");
            var watch = Stopwatch.StartNew();
            IReadOnlyList<(NewUserItem Item, OperationResult Result)> results;
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    results = newUsers is null
                        ? [.. items.Select(item => (item, Unavailable().Result))]
                        : await newUsers.ApplyAsync(items, loaded.Assets, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    results = [.. items.Select(item => (item, OperationResult.Fail(OperationErrorCode.Unknown, ex.Message)))];
                }

                if (attempt >= hooks.Retries || !results.Any(r => IsWorthRetrying(r.Result)))
                    break;
                await hooks.Delay(cancellationToken).ConfigureAwait(false);
            }

            foreach (var (item, result) in results)
            {
                var message = result.IsSuccess && result.Status != OperationStatus.PartialSuccess
                    ? $"para novos usuários, {item.Description}."
                    : $"para novos usuários, {item.Description}: {result.Message}";
                Add(steps, $"newUsers:{item.Name}", result.IsSuccess ? ProvisioningStepStatus.Applied : ProvisioningStepStatus.Failed,
                    message, watch.ElapsedMilliseconds, result.Status == OperationStatus.PartialSuccess);
                hooks.Finished(steps[^1], $"para novos usuários, {item.Description}");
            }
        }

        Task<bool> ChangeStepAsync(string name, string description, WindowsChange change)
        {
            var userPart = hooks.SkipUserSettings && change.Actions.Any(a => a.Scopes.HasFlag(WindowsScopes.CurrentUser));
            if (userPart)
            {
                // Sobra só o que é da máquina.
                var machineOnly = change.Actions.Where(a => a.Scopes.HasFlag(WindowsScopes.Machine))
                    .Select(a => a with { Scopes = a.Scopes & ~WindowsScopes.CurrentUser }).ToList();
                if (machineOnly.Count == 0)
                    return UserStepAsync(name, description, Unavailable);
                change = change with { Actions = machineOnly };
            }

            return StepAsync(name, description, async () =>
            {
                var result = windows is null ? await Unavailable() : await windows.ApplyAsync(change, cancellationToken);
                return userPart && result.IsSuccess && result.Status != OperationStatus.NeedsReboot
                    ? new(OperationStatus.PartialSuccess, Message: "só a parte da máquina foi aplicada; a do usuário não, porque o administrador é outra conta.")
                    : result;
            });
        }

        Task<bool> UserStepAsync(string name, string description, Func<Task<OperationResult>> action)
        {
            if (!hooks.SkipUserSettings || dryRun || hooks.IsDone(name))
                return StepAsync(name, description, action);

            Add(steps, name, ProvisioningStepStatus.Skipped, $"{description}: {OtherAccount}", 0, warning: true);
            hooks.Finished(steps[^1], description);
            return Task.FromResult(true);
        }

        Task<bool> MachineStepAsync(string name, string description, Func<MachineSettingsApplier, Task<OperationResult>> action) =>
            StepAsync(name, description, () => machine is null ? Unavailable() : action(machine));

        async Task<bool> StepAsync(string name, string description, Func<Task<OperationResult>> action)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (dryRun)
            {
                Add(steps, name, ProvisioningStepStatus.Skipped, $"dry-run: {description}.", 0);
                return true;
            }

            if (hooks.IsDone(name))
            {
                Add(steps, name, ProvisioningStepStatus.Skipped, AlreadyDone, 0);
                hooks.Finished(steps[^1], description);
                return true;
            }

            hooks.Starting(description);
            var watch = Stopwatch.StartNew();
            OperationResult result;
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    result = await action().ConfigureAwait(false);
                    // Os provedores devolvem o cancelamento como resultado; não é uma falha da etapa.
                    if (!result.IsSuccess)
                        cancellationToken.ThrowIfCancellationRequested();
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    // Um provedor que lança (inclusive por tempo esgotado) não pode abortar os demais itens.
                    result = OperationResult.Fail(OperationErrorCode.Unknown, ex.Message);
                }

                if (attempt >= hooks.Retries || !IsWorthRetrying(result))
                    break;
                await hooks.Delay(cancellationToken).ConfigureAwait(false);
            }

            var message = result.IsSuccess
                ? result.Status == OperationStatus.PartialSuccess ? $"{description}: {result.Message}"
                : result.Status == OperationStatus.NeedsReboot ? $"{description} (reinicialização necessária)." : $"{description}."
                : $"{description}: {result.Message}";
            Add(steps, name, result.IsSuccess ? ProvisioningStepStatus.Applied : ProvisioningStepStatus.Failed,
                message, watch.ElapsedMilliseconds, result.Status == OperationStatus.PartialSuccess);
            steps[^1] = steps[^1] with
            {
                NeedsReboot = result.Status == OperationStatus.NeedsReboot,
                NeedsNetwork = result.ErrorCode == OperationErrorCode.NetworkUnavailable,
            };
            hooks.Finished(steps[^1], description);
            return result.IsSuccess;
        }
    }

    private static string Describe(ThemeSection theme) =>
        $"apps {theme.AppsMode}, sistema {theme.SystemMode}, destaque {theme.AccentColorHex ?? "inalterado"}, "
        + $"transparência {(theme.EnableTransparency is { } on ? on ? "ligada" : "desligada" : "inalterada")}";

    private void Add(List<ProvisioningStep> steps, string name, ProvisioningStepStatus status, string message, long duration, bool warning = false)
    {
        steps.Add(new(name, status, message, duration) { Warning = warning });
        _log.Write($"{name}: {status}{(warning ? " (aviso)" : string.Empty)} - {message}");
    }
}
