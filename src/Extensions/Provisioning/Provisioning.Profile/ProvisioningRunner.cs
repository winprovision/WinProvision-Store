using System.Diagnostics;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>
/// Aplica um perfil na ordem: validação → tema → barra de tarefas → papel de parede → política de bloqueio → sistema → pacotes → recursos avançados.
/// Uma etapa que falha não impede as demais, exceto a validação. Com <c>dryRun</c> só descreve o que faria.
/// </summary>
public sealed class ProvisioningRunner(
    ThemeApplier theme,
    TaskbarApplier taskbar,
    SystemSettingsApplier settings,
    WallpaperApplier wallpaper,
    WallpaperLockPolicy wallpaperLock,
    IProfilePackageApplier packages,
    TerminalSettingsApplier terminal,
    AdvancedFeaturesApplier advanced,
    ProvisioningLog? log = null,
    IDesktopShell? desktop = null)
{
    private readonly ProvisioningLog _log = log ?? ProvisioningLog.Default;

    public async Task<ProvisioningReport> RunAsync(
        LoadedProfile loaded,
        bool dryRun = false,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(loaded);
        var profile = loaded.Profile;
        var steps = new List<ProvisioningStep>();
        var shellChanged = false;
        _log.Write($"{ProvisioningHistory.Start}{(dryRun ? " (dry-run)" : string.Empty)}: {profile.Metadata?.Name ?? "perfil sem nome"}.");

        var errors = ProvisioningProfileValidator.Validate(profile);
        if (errors.Count > 0)
        {
            Add(steps, "validation", ProvisioningStepStatus.Failed, string.Join(" ", errors), 0);
            if (shellChanged && !dryRun && desktop is not null)
        {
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

        _log.Write(ProvisioningHistory.End);
            return new ProvisioningReport(dryRun, steps);
        }

        Add(steps, "validation", ProvisioningStepStatus.Applied, "perfil válido.", 0);

        if (profile.Theme is { } themeSection)
        {
            if (await StepAsync("theme", Describe(themeSection), () => Task.FromResult(theme.Apply(themeSection))))
                shellChanged = true;
        }
        else
        {
            Add(steps, "theme", ProvisioningStepStatus.Skipped, "o perfil não define tema.", 0);
        }

        if (profile.Taskbar is { } taskbarSection)
        {
            if (await StepAsync("taskbar", "ajustar a barra de tarefas", () => taskbar.ApplyAsync(taskbarSection, cancellationToken)))
                shellChanged = true;
        }

        var wallpaperFailed = false;
        if (profile.Wallpaper is { Mode: not WallpaperMode.None } section)
        {
            var description = $"{section.Mode} ({section.Fit}), {section.Items.Count} imagem(ns)";
            wallpaperFailed = !await StepAsync("wallpaper", description, () => wallpaper.ApplyAsync(section, loaded.Assets, cancellationToken));
        }
        else
        {
            Add(steps, "wallpaper", ProvisioningStepStatus.Skipped, "o perfil não troca o papel de parede.", 0);
        }

        // Sem a seção, a política existente fica como está. Bloquear depois de uma falha prenderia a imagem antiga.
        if (profile.Wallpaper is not { } lockSection)
            Add(steps, "wallpaperLock", ProvisioningStepStatus.Skipped, "o perfil não define papel de parede.", 0);
        else if (wallpaperFailed && lockSection.LockChanges)
            Add(steps, "wallpaperLock", ProvisioningStepStatus.Skipped, "o papel de parede falhou; o bloqueio não foi aplicado.", 0);
        else if (await StepAsync("wallpaperLock", lockSection.LockChanges ? "bloquear a troca do papel de parede" : "liberar a troca do papel de parede",
                () => Task.FromResult(wallpaperLock.Apply(lockSection.LockChanges))))
        {
            shellChanged = true;
        }

        if (profile.Explorer is { } explorer)
        {
            if (explorer.ShowFileExtensions is not null || explorer.ShowHiddenFiles is not null || explorer.OpenExplorerToThisPc is not null)
            {
                if (await StepAsync("explorer", "ajustar o Explorador (vale nas próximas janelas)", () => Task.FromResult(settings.ApplyExplorer(explorer))))
                    shellChanged = true;
            }
            if (explorer.PowerPlan is { } plan)
                await StepAsync("powerPlan", $"ativar o plano de energia {plan}", () => settings.ApplyPowerPlanAsync(plan, cancellationToken));
        }

        if (profile.System is { } system)
        {
            if (system.DnsPreset is { } preset)
                await StepAsync("dns", $"configurar o DNS ({preset})", () => settings.ApplyDnsAsync(system, cancellationToken));
            if (system.EnableLongPaths is { } longPaths)
                await StepAsync("longPaths", longPaths ? "habilitar caminhos longos" : "desabilitar caminhos longos",
                    () => settings.ApplyLongPathsAsync(longPaths, cancellationToken));
            if (system.PowerShellExecutionPolicy is not null)
                await StepAsync("powershellPolicy", "permitir scripts do PowerShell do usuário (RemoteSigned)",
                    () => settings.ApplyExecutionPolicyAsync(cancellationToken));
        }

        foreach (var package in profile.Packages)
        {
            var item = new PackageApplyItem(
                package.Provider == "store" ? "msstore" : package.Provider!,
                package.Id!,
                Version: null,
                package.Scope switch { "user" => PackageScope.User, "machine" => PackageScope.Machine, _ => PackageScope.Default });
            await StepAsync($"package:{package.Provider}:{package.Id}", $"instalar {package.DisplayName ?? package.Id}",
                () => packages.InstallAsync(item, progress, cancellationToken));
        }

        // Depois dos pacotes: o Terminal e os aplicativos associados podem ter acabado de ser instalados.
        if (profile.TerminalProfile is { } terminalSection)
            await StepAsync("terminal", "ajustar o Windows Terminal", () => Task.FromResult(terminal.Apply(terminalSection)));

        // Os valores das variáveis não vão para o log.
        foreach (var variable in profile.EnvironmentVariables ?? [])
            await StepAsync($"env:{variable.Scope}:{variable.Name}", $"gravar a variável {variable.Name}",
                () => advanced.ApplyVariableAsync(variable, cancellationToken));

        if (profile.FileAssociations is { Count: > 0 } associations)
            await StepAsync("fileAssociations", $"importar {associations.Count} associação(ões) para as novas contas de usuário",
                () => advanced.ApplyAssociationsAsync(associations, cancellationToken));

        foreach (var drive in profile.NetworkDrives ?? [])
            await StepAsync($"drive:{drive.Letter}", $"mapear {drive.Letter} para {drive.Path}",
                () => advanced.ApplyDriveAsync(drive, cancellationToken));

        if (shellChanged && !dryRun && desktop is not null)
        {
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

        _log.Write(ProvisioningHistory.End);

        return new ProvisioningReport(dryRun, steps);

        async Task<bool> StepAsync(string name, string description, Func<Task<OperationResult>> action)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (dryRun)
            {
                Add(steps, name, ProvisioningStepStatus.Skipped, $"dry-run: {description}.", 0);
                return true;
            }

            var watch = Stopwatch.StartNew();
            OperationResult result;
            try
            {
                result = await action().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Um provedor que lança não pode abortar os demais itens.
                result = OperationResult.Fail(OperationErrorCode.Unknown, ex.Message);
            }

            var message = result.IsSuccess
                ? result.Status == OperationStatus.PartialSuccess ? $"{description}: {result.Message}"
                : result.Status == OperationStatus.NeedsReboot ? $"{description} (reinicialização necessária)." : $"{description}."
                : $"{description}: {result.Message}";
            Add(steps, name, result.IsSuccess ? ProvisioningStepStatus.Applied : ProvisioningStepStatus.Failed,
                message, watch.ElapsedMilliseconds, result.Status == OperationStatus.PartialSuccess);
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
