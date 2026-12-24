using System.Diagnostics;
using System.Security.Cryptography;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Contracts.Provisioning;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>
/// Aplica um perfil na ordem: validação → tema → barra de tarefas → papel de parede → política de bloqueio → sistema → pacotes → Office → recursos avançados.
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
    IDesktopShell? desktop = null,
    IProfileOfficeApplier? office = null,
    ProvisioningCheckpointStore? checkpoints = null,
    MachineSettingsApplier? machine = null,
    TempCleanupApplier? cleanup = null)
{
    private readonly ProvisioningLog _log = log ?? ProvisioningLog.Default;

    /// <summary>Cancelar interrompe na etapa atual e lança <see cref="OperationCanceledException"/>; o que já foi aplicado permanece.</summary>
    public async Task<ProvisioningReport> RunAsync(
        LoadedProfile loaded,
        bool dryRun = false,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(loaded);
        packages.BeginRun();
        try
        {
            return await RunCoreAsync(loaded, dryRun, progress, cancellationToken).ConfigureAwait(false);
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
        bool dryRun,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var profile = loaded.Profile;
        var steps = new List<ProvisioningStep>();
        var shellChanged = false;
        var checkpoint = dryRun ? null : checkpoints?.Open(profile.Metadata?.Name ?? string.Empty);
        _log.Write($"{ProvisioningHistory.Start}{(dryRun ? " (dry-run)" : string.Empty)}: {profile.Metadata?.Name ?? "perfil sem nome"}.");

        var errors = ProvisioningProfileValidator.Validate(profile);
        if (errors.Count > 0)
        {
            Add(steps, "validation", ProvisioningStepStatus.Failed, string.Join(" ", errors), 0);
            _log.Write(ProvisioningHistory.End);
            return new ProvisioningReport(dryRun, steps);
        }

        Add(steps, "validation", ProvisioningStepStatus.Applied, "perfil válido.", 0);

        if (profile.Appearance?.Theme is { } themeSection)
        {
            if (await StepAsync("theme", Describe(themeSection), () => Task.FromResult(theme.Apply(themeSection))))
                shellChanged = true;
        }
        else
        {
            Add(steps, "theme", ProvisioningStepStatus.Skipped, "o perfil não define tema.", 0);
        }

        if (profile.Appearance?.Taskbar is { } taskbarSection)
        {
            if (await StepAsync("taskbar", "ajustar a barra de tarefas", () => taskbar.ApplyAsync(taskbarSection, cancellationToken)))
                shellChanged = true;
        }

        var wallpaperFailed = false;
        if (profile.Appearance?.Wallpaper is { Mode: not WallpaperMode.None } section)
        {
            var description = $"{section.Mode} ({section.Fit}), {section.Items.Count} imagem(ns)";
            wallpaperFailed = !await StepAsync("wallpaper", description, () => wallpaper.ApplyAsync(section, loaded.Assets, cancellationToken));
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
        else if (await StepAsync("wallpaperLock", lockSection.LockChanges ? "bloquear a troca do papel de parede" : "liberar a troca do papel de parede",
                () => Task.FromResult(wallpaperLock.Apply(lockSection.LockChanges))))
        {
            shellChanged = true;
        }

        var system = profile.System;
        if (system?.Explorer is { } explorer
            && (explorer.ShowFileExtensions is not null || explorer.ShowHiddenFiles is not null || explorer.OpenExplorerToThisPc is not null))
        {
            if (await StepAsync("explorer", "ajustar o Explorador (vale nas próximas janelas)", () => Task.FromResult(settings.ApplyExplorer(explorer))))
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
            await StepAsync("powershellPolicy", "permitir scripts do PowerShell do usuário (RemoteSigned)",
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

        foreach (var package in profile.Software?.Packages ?? [])
        {
            var item = new PackageApplyItem(
                package.Provider == "store" ? "msstore" : package.Provider!,
                package.Id!,
                Version: null,
                package.Scope switch { "user" => PackageScope.User, "machine" => PackageScope.Machine, _ => PackageScope.Default });
            var name = $"package:{package.Provider}:{package.Id}";
            var description = $"instalar {package.DisplayName ?? package.Id}";
            var key = $"{name}:{item.Scope}";
            cancellationToken.ThrowIfCancellationRequested();
            if (AlreadyHandled(name, key, description))
                continue;

            if (!dryRun && await packages.IsInstalledAsync(item, cancellationToken).ConfigureAwait(false))
            {
                Add(steps, name, ProvisioningStepStatus.Skipped, $"{package.DisplayName ?? package.Id} já está instalado.", 0);
                continue;
            }

            checkpoint?.Set(key, CheckpointState.Started);
            try
            {
                Remember(key, await StepAsync(name, description,
                    () => packages.InstallAsync(item, progress, cancellationToken)));
            }
            catch (OperationCanceledException)
            {
                // Cancelado pela pessoa: tentar de novo é o esperado. Só uma queda deixa o item incerto.
                checkpoint?.Forget(key);
                throw;
            }
        }

        if (profile.Software?.Office is { } officeSection)
            await OfficeStepAsync(officeSection);

        // Depois dos pacotes: o Terminal e os aplicativos associados podem ter acabado de ser instalados.
        if (system?.Terminal is { } terminalSection)
            await StepAsync("terminal", "ajustar o Windows Terminal", () => Task.FromResult(terminal.Apply(terminalSection)));

        // Os valores das variáveis não vão para o log.
        foreach (var variable in system?.EnvironmentVariables ?? [])
            await StepAsync($"env:{variable.Scope}:{variable.Name}", $"gravar a variável {variable.Name}",
                () => advanced.ApplyVariableAsync(variable, cancellationToken));

        if (system?.FileAssociations is { Count: > 0 } associations)
            await StepAsync("fileAssociations", $"importar {associations.Count} associação(ões) para as novas contas de usuário",
                () => advanced.ApplyAssociationsAsync(associations, cancellationToken));

        foreach (var drive in system?.NetworkDrives ?? [])
            await StepAsync($"drive:{drive.Letter}", $"mapear {drive.Letter} para {drive.Path}",
                () => advanced.ApplyDriveAsync(drive, cancellationToken));

        // Por último: os instaladores acabaram de usar as pastas temporárias.
        if (system?.TempCleanup is { } temp && (temp.UserTemp == true || temp.WindowsTemp == true))
            await StepAsync("tempCleanup", "apagar arquivos temporários antigos", () => cleanup is null
                ? Task.FromResult(OperationResult.Fail(OperationErrorCode.NotSupported, "a limpeza não está disponível neste host."))
                : cleanup.ApplyAsync(temp, cancellationToken));

        if (shellChanged && !dryRun)
            RefreshShell();

        if (steps.All(step => step.Status != ProvisioningStepStatus.Failed && !step.Warning))
            checkpoint?.Clear();

        _log.Write(ProvisioningHistory.End);

        return new ProvisioningReport(dryRun, steps);

        // Falha do Office é aviso: o restante do perfil já valeu e o Office pode ser reinstalado depois.
        async Task OfficeStepAsync(OfficeSection section)
        {
            var description = section.ConfigurationFile is not null ? "instalar o Office pelo configuration.xml do perfil" : $"instalar o Office {section.ProductId}";
            if (dryRun)
            {
                Add(steps, "office", ProvisioningStepStatus.Skipped, $"dry-run: {description}.", 0);
                return;
            }

            var key = $"office:{section.ProductId}:{section.Channel}:{section.Architecture}:{section.ConfigurationFile?.Sha256}:"
                + $"{string.Join(',', section.Languages ?? [])}:{string.Join(',', section.ExcludedApps ?? [])}";
            if (AlreadyHandled("office", key, description))
                return;

            checkpoint?.Set(key, CheckpointState.Started);
            var watch = Stopwatch.StartNew();
            OperationResult result;
            try
            {
                result = office is null
                    ? OperationResult.Fail(OperationErrorCode.NotSupported, "a instalação do Office não está disponível neste host.")
                    : await PrepareOfficeAsync(section) is { } request
                        ? await office.InstallAsync(request, progress, cancellationToken).ConfigureAwait(false)
                        : OperationResult.Fail(OperationErrorCode.InvalidArgument, "não foi possível obter o configuration.xml do perfil.");
                if (!result.IsSuccess)
                    cancellationToken.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                checkpoint?.Forget(key);
                throw;
            }
            catch (Exception ex)
            {
                result = OperationResult.Fail(OperationErrorCode.Unknown, ex.Message);
            }

            Remember(key, result.IsSuccess);
            if (result.IsSuccess)
                Add(steps, "office", ProvisioningStepStatus.Applied, $"{description}.", watch.ElapsedMilliseconds);
            else
                Add(steps, "office", ProvisioningStepStatus.Skipped, $"Office não instalado ({result.Message}); o restante do perfil foi aplicado.", watch.ElapsedMilliseconds, warning: true);
        }

        async Task<ProfileOfficeRequest?> PrepareOfficeAsync(OfficeSection section)
        {
            if (section.ConfigurationFile is not { } file)
            {
                return new ProfileOfficeRequest(
                    ProductId: section.ProductId,
                    Channel: section.Channel,
                    Languages: section.Languages,
                    Architecture: section.Architecture == OfficeArchitecture.X86 ? "x86" : "x64",
                    ExcludedApps: section.ExcludedApps);
            }

            var local = await loaded.Assets.GetFileAsync(file, cancellationToken).ConfigureAwait(false);
            if (!local.IsSuccess || local.Value is null)
                throw new InvalidOperationException(local.Message ?? "configuration.xml não encontrado.");

            await using var stream = File.OpenRead(local.Value);
            var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
            if (!hash.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("o configuration.xml não confere com o sha256 do perfil.");
            return new ProfileOfficeRequest(ConfigurationPath: local.Value);
        }

        // Instalado antes: pula. Interrompido no meio: pula uma vez e avisa, sem repetir o instalador às cegas.
        bool AlreadyHandled(string name, string key, string description)
        {
            switch (checkpoint?.StateOf(key))
            {
                case CheckpointState.Done:
                    Add(steps, name, ProvisioningStepStatus.Skipped, $"{description}: já concluído numa execução anterior.", 0);
                    return true;
                case CheckpointState.Started:
                    checkpoint.Forget(key);
                    Add(steps, name, ProvisioningStepStatus.Skipped,
                        $"{description}: a execução anterior foi interrompida durante este item; confira se ficou instalado e aplique de novo se preciso.", 0, warning: true);
                    return true;
                default:
                    return false;
            }
        }

        // Falha não fica registrada: a próxima execução tenta de novo.
        void Remember(string key, bool succeeded)
        {
            if (succeeded)
                checkpoint?.Set(key, CheckpointState.Done);
            else
                checkpoint?.Forget(key);
        }

        Task<bool> MachineStepAsync(string name, string description, Func<MachineSettingsApplier, Task<OperationResult>> action) =>
            StepAsync(name, description, () => machine is null
                ? Task.FromResult(OperationResult.Fail(OperationErrorCode.NotSupported, "este ajuste não está disponível neste host."))
                : action(machine));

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
                // Os provedores devolvem o cancelamento como resultado; não é uma falha da etapa.
                if (!result.IsSuccess)
                    cancellationToken.ThrowIfCancellationRequested();
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // Um provedor que lança (inclusive por tempo esgotado) não pode abortar os demais itens.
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
