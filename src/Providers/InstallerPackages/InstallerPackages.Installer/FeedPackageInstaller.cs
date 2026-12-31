// Adaptado de UniGetUI.PackageEngine.Managers.WinInstaller.Internal.WinInstallerRunner e Generic.InstallerFeeds.FeedStaging — Copyright (c) 2025 Martí Climent — MIT License.
// Origem: https://github.com/Devolutions/UniGetUI. Ver THIRD-PARTY-NOTICES.md (BLOCO-429).
using System.ComponentModel;
using WinProvision.Contracts.Download;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Core.Diagnostics;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Core.Security;
using WinProvision.Core.Storage;
using WinProvision.Core.Tools;
using WinProvision.Core.WindowsApi;
using WinProvision.Providers.InstallerPackages.Interop;

namespace WinProvision.Providers.InstallerPackages.Installer;

/// <summary>
/// Copia (pasta) ou baixa (https) o instalador para uma pasta própria, confere hash, identidade e assinatura com o arquivo
/// preso contra gravação e só então o executa. Sem <c>cmd.exe</c>; elevação só por <see cref="IElevationService"/>.
/// </summary>
public sealed class FeedPackageInstaller(
    IProcessRunner processRunner,
    IElevationService elevation,
    IDownloadService downloads,
    Func<string, bool>? isSigned = null,
    Func<CancellationToken, Task>? waitForInstaller = null,
    Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    private const string Stage = "installer";
    private const int ErrorElevationRequired = 740;
    private const int MsiBusy = 1618;
    private const int MaxLoggedErrors = 15;

    private readonly Func<string, bool> _isSigned = isSigned ?? AuthenticodeVerifier.HasValidSignature;
    private readonly Func<CancellationToken, Task> _waitForInstaller = waitForInstaller ?? WindowsInstallerLock.WaitBeforeRetryAsync;

    /// <summary>Quem assinou o arquivo, quando o Windows aceita a assinatura.</summary>
    public string? Signer(string path) => _isSigned(path) ? AuthenticodeVerifier.SignerName(path) ?? "assinatura válida" : null;

    public static string MsiExecPath => Path.Combine(Environment.SystemDirectory, "msiexec.exe");

    public async Task<OperationResult> InstallAsync(FeedOffer offer, InstallRequest request,
        IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(offer);
        ArgumentNullException.ThrowIfNull(request);
        var item = offer.Item;
        if (request.Silent && item.Details.InstallArguments is null && InstallerKinds.InstallArguments(item.Details.Kind) is null)
            return OperationResult.Fail(OperationErrorCode.NotSupported,
                $"'{item.Name}' não tem instalação silenciosa conhecida. Use a instalação interativa (na linha de comando, --interactive) ou informe \"installArguments\" no .json ao lado do instalador.");

        return await WithStagedAsync(offer, progress, async (staged, folder) =>
        {
            if (!_isSigned(staged))
            {
                if (!offer.Feed.AllowUnsigned)
                    return OperationResult.Fail(OperationErrorCode.InvalidArgument,
                        $"O instalador de '{item.Name}' não tem uma assinatura digital válida. Para aceitá-lo assim mesmo, permita instaladores sem assinatura na fonte '{offer.Feed.Name}'.");
                AppLog.Warn($"O instalador de {item.Id} não tem assinatura válida; a fonte '{offer.Feed.Name}' permite.");
            }

            var log = Path.Combine(folder, "install.log");
            var (file, arguments) = InstallCommand(item, staged, log, request);
            var elevated = request.RunElevated || (item.Details.Kind == InstallerKind.Msi ? !item.Details.PerUser : item.Details.PerMachine);

            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new OperationProgress(Stage, Message: $"Instalando {item.Name} {item.Version}..."));
            var result = await RunAsync(file, arguments, folder, elevated, item.Name, item.Details, cancellationToken).ConfigureAwait(false);
            if (!result.IsSuccess && File.Exists(log))
                LogMsiErrors(item.Id, log);
            return result;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Guarda o instalador conferido em <paramref name="directory"/>, sem executá-lo.</summary>
    public Task<OperationResult> DownloadAsync(FeedOffer offer, string directory,
        IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(offer);
        return WithStagedAsync(offer, progress, (staged, _) =>
        {
            Directory.CreateDirectory(directory);
            var target = Path.Combine(directory, Path.GetFileName(staged));
            File.Copy(staged, target, overwrite: true);
            return Task.FromResult(OperationResult.Ok($"Instalador salvo em {target}."));
        }, cancellationToken);
    }

    public async Task<OperationResult> UninstallAsync(string name, InstallerDetails details, ArpEntry entry, UninstallRequest request,
        Func<IReadOnlyList<ArpEntry>> readEntries, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (PlanUninstall(details, entry, request) is not { } plan)
            return OperationResult.Fail(OperationErrorCode.NotSupported,
                $"Não há como desinstalar '{name}' em silêncio. Use Configurações → Aplicativos do Windows ou informe \"uninstallArguments\" no feed.");

        var uninstaller = new LocalUninstaller(RunForUninstallerAsync, elevation, waitForInstaller: _waitForInstaller, delay: delay,
            isRegistered: _ => readEntries().Any(e => e.PerMachine == entry.PerMachine && string.Equals(e.Key, entry.Key, StringComparison.OrdinalIgnoreCase)));
        return await uninstaller.UninstallAsync(plan, name, request.RunElevated, progress, cancellationToken).ConfigureAwait(false);
    }

    internal static (string File, IReadOnlyList<string> Arguments) InstallCommand(FeedItem item, string staged, string log, InstallRequest request)
    {
        var details = item.Details;
        List<string> arguments = details.Kind == InstallerKind.Msi ? ["/i", staged] : [];
        if (request.Silent)
            arguments.AddRange(Split(details.InstallArguments ?? InstallerKinds.InstallArguments(details.Kind)
                ?? throw new InvalidDataException($"Não há parâmetros silenciosos conhecidos para {item.Name}.")));
        arguments.AddRange(Split(details.CustomArguments));
        arguments.AddRange(Split(request.CustomArguments));
        arguments.AddRange(request.ExtraArguments);
        if (details.Kind != InstallerKind.Msi)
            return (staged, arguments);
        arguments.AddRange(["/l*v", log]);
        return (MsiExecPath, arguments);
    }

    internal static LocalUninstallPlan? PlanUninstall(InstallerDetails details, ArpEntry entry, UninstallRequest request)
    {
        var given = details.UninstallArguments;
        if (entry.WindowsInstaller && InstallerDetails.ParseGuid(entry.Key) is { } productCode)
            return new LocalUninstallPlan(LocalUninstallKind.Msiexec, MsiExecPath,
                ["/x", productCode, .. request.Silent ? Split(given ?? "/qn /norestart") : [], .. request.ExtraArguments], entry.PerMachine);

        if (request.Silent && given is null && TryCommand(entry.QuietUninstallString, out var quietFile, out var quietArguments))
            return new LocalUninstallPlan(LocalUninstallKind.QuietString, quietFile, [.. quietArguments, .. request.ExtraArguments], entry.PerMachine);

        var kind = details.Kind != InstallerKind.Msi ? details.Kind
            : entry.Key.EndsWith("_is1", StringComparison.OrdinalIgnoreCase) ? InstallerKind.Inno
            : entry.BundleUpgradeCodes.Count > 0 ? InstallerKind.Burn
            : InstallerKind.Exe;
        var silent = given ?? InstallerKinds.UninstallArguments(kind);
        if ((request.Silent && silent is null) || !TryCommand(entry.UninstallString, out var file, out var arguments))
            return null;
        return new LocalUninstallPlan(LocalUninstallKind.QuietString, file,
            [.. arguments, .. request.Silent ? Split(silent) : [], .. request.ExtraArguments], entry.PerMachine);
    }

    /// <summary>Nome seguro para o arquivo copiado: o original quando só tem caracteres comuns.</summary>
    internal static string StagedName(FeedItem item)
    {
        var name = Uri.UnescapeDataString(Path.GetFileName(item.Location.AbsolutePath));
        var extension = item.Details.Kind == InstallerKind.Msi ? ".msi" : ".exe";
        return name.Length is > 4 and < 120 && name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)
            && name.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '.' or '_' or '-' or '(' or ')' or '+')
            ? name
            : "setup" + extension;
    }

    private async Task<OperationResult> WithStagedAsync(FeedOffer offer, IProgress<OperationProgress>? progress,
        Func<string, string, Task<OperationResult>> use, CancellationToken cancellationToken)
    {
        var item = offer.Item;
        var folder = Directory.CreateTempSubdirectory("WinProvision-installer-").FullName;
        try
        {
            var staged = Path.Combine(folder, StagedName(item));
            if (item.Location.IsFile)
            {
                progress?.Report(new OperationProgress(Stage, Message: $"Copiando {item.Location.LocalPath}..."));
                await using var source = new FileStream(item.Location.LocalPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
                await using var target = File.Create(staged);
                await source.CopyToAsync(target, 1 << 20, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                var downloaded = await downloads.DownloadAsync(
                    new DownloadRequest(item.Location, staged, item.Sha256!, item.Size > 0 ? item.Size : null), progress, cancellationToken).ConfigureAwait(false);
                if (!downloaded.IsSuccess)
                    return downloaded;
            }

            // Preso contra gravação da conferência até o fim da execução: o que foi verificado é o que roda.
            using var held = new FileStream(staged, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (item.Sha256 is { } expected
                && !string.Equals(await FileHashing.Sha256FileAsync(staged, cancellationToken).ConfigureAwait(false), expected, StringComparison.OrdinalIgnoreCase))
                return OperationResult.Fail(OperationErrorCode.HashMismatch, $"O SHA-256 do instalador de '{item.Name}' não é o anunciado pelo feed.");
            if (item.Location.IsFile)
                VerifyIdentity(item, staged);
            return await use(staged, folder).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return OperationResult.CancelledResult($"Operação de '{item.Name}' cancelada.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return OperationResult.Fail(OperationErrorCode.CatalogError, $"Instalador de '{item.Name}': {ex.Message}");
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Debug($"Pasta temporária {folder} não removida: {ex.Message}");
            }
        }
    }

    // Uma pasta não anuncia hash: confere se o arquivo copiado ainda é o pacote que foi listado.
    private static void VerifyIdentity(FeedItem item, string staged)
    {
        var original = item.Location.LocalPath;
        var manifest = InstallerFile.ReadManifest(original);
        var stem = Path.GetFileNameWithoutExtension(original);
        var actual = InstallerFile.IsMsi(staged)
            ? InstallerFile.FromMsi(MsiDatabase.Read(staged), manifest, stem)
            : InstallerFile.FromExe(PeReader.Read(staged), manifest, stem);
        if (!string.Equals(actual.Id, item.Id, StringComparison.OrdinalIgnoreCase) || actual.Version != item.Version)
            throw new InvalidDataException($"o arquivo é {actual.Id} {actual.Version}, mas o feed anunciou {item.Id} {item.Version}. Recarregue a lista e tente de novo.");
    }

    private async Task<OperationResult> RunAsync(string file, IReadOnlyList<string> arguments, string folder, bool elevated, string name,
        InstallerDetails details, CancellationToken cancellationToken)
    {
        for (var retried = false; ;)
        {
            var (command, commandArguments) = (file, arguments);
            if (elevated)
            {
                var prepared = await elevation.PrepareAsync(file, arguments, cancellationToken).ConfigureAwait(false);
                if (prepared.Value is null)
                    return prepared.Status == OperationStatus.Cancelled
                        ? OperationResult.CancelledResult(prepared.Message ?? $"Instalação de '{name}' cancelada.")
                        : OperationResult.ElevationRequired(prepared.Message ?? $"'{name}' exige privilégios de administrador.");
                (command, commandArguments) = (prepared.Value.FileName, prepared.Value.Arguments);
            }

            ProcessRunResult run;
            try
            {
                // Iniciado, o instalador vai até o fim: interrompê-lo no meio deixaria o programa pela metade.
                run = await processRunner.RunAsync(new ProcessRunOptions(command, commandArguments, folder, CloseStandardInput: true), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorElevationRequired && !elevated)
            {
                elevated = true;
                continue;
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                return OperationResult.Fail(OperationErrorCode.ProcessLaunchFailed, $"Não foi possível iniciar o instalador de '{name}': {ex.Message}");
            }

            if (run.ExitCode == MsiBusy && !retried)
            {
                retried = true;
                await _waitForInstaller(cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (ElevatorCommandLine.IsRefusal(command, run.ExitCode))
                return OperationResult.ElevationRequired($"'{name}' exige privilégios de administrador, que não foram concedidos.");

            // O que o manifesto declara vale antes da tabela padrão.
            if (details.RebootCodes?.Contains(run.ExitCode) == true)
                return OperationResult.RebootRequired($"Instalação concluída: {name}. Reinicialização necessária.");
            // Há manifestos que listam 3010 como sucesso; o pedido de reinicialização não pode se perder por isso.
            if (details.SuccessCodes?.Contains(run.ExitCode) == true && run.ExitCode is not (3010 or 1641))
                return OperationResult.Ok($"Instalação concluída: {name}.");

            return run.ExitCode switch
            {
                0 => OperationResult.Ok($"Instalação concluída: {name}."),
                3010 or 1641 => OperationResult.RebootRequired($"Instalação concluída: {name}. Reinicialização necessária."),
                1602 or 1223 => OperationResult.CancelledResult($"Instalação de '{name}' cancelada."),
                MsiBusy => OperationResult.Fail(OperationErrorCode.InstallerLocked, "Outra instalação está em andamento no Windows.", MsiBusy),
                var code => OperationResult.Fail(OperationErrorCode.ProcessNonZeroExit, $"O instalador de '{name}' terminou com código {code}.", code),
            };
        }
    }

    private async Task<OperationResult<ProcessRunResult>> RunForUninstallerAsync(string file, IReadOnlyList<string> arguments,
        Action<string>? output, TimeSpan? timeout, CancellationToken cancellationToken)
    {
        try
        {
            return OperationResults.Ok(await processRunner.RunAsync(
                new ProcessRunOptions(file, arguments, Timeout: timeout, OnStandardOutput: output, CloseStandardInput: true), cancellationToken).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return OperationResults.Fail<ProcessRunResult>(OperationErrorCode.ProcessLaunchFailed, $"Não foi possível iniciar o desinstalador: {ex.Message}",
                (ex as Win32Exception)?.NativeErrorCode);
        }
    }

    private static bool TryCommand(string? commandLine, out string file, out List<string> arguments)
    {
        if (!LocalUninstallPlanner.TrySplitCommandLine(Environment.ExpandEnvironmentVariables(commandLine ?? ""), out file, out arguments))
            return false;
        if (!Path.IsPathFullyQualified(file))
            file = Path.Combine(Environment.SystemDirectory, file);
        return File.Exists(file);
    }

    // A divisão de argumentos do planejador parte de uma linha de comando inteira.
    private static List<string> Split(string? arguments) =>
        LocalUninstallPlanner.TrySplitCommandLine("\"x.exe\" " + arguments, out _, out var split) ? split : [];

    private static void LogMsiErrors(string id, string log)
    {
        try
        {
            foreach (var line in File.ReadLines(log).Where(l => l.Contains("error", StringComparison.OrdinalIgnoreCase)
                && !l.Contains("ErrorDialog", StringComparison.Ordinal) && !l.Contains("FROM `Error`", StringComparison.Ordinal)).TakeLast(MaxLoggedErrors))
                AppLog.Warn($"{id}: {line.Trim()}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Debug($"Log do Windows Installer de {id} ilegível: {ex.Message}");
        }
    }
}
