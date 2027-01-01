using System.Globalization;
using System.Xml;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Provisioning;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Process;
using WinProvision.Extensions.WinPe.Disk;

namespace WinProvision.Extensions.WinPe.Agent;

/// <summary>
/// Executa as etapas de pós-aplicação no Windows aplicado em <c>W:\</c>:
/// <c>bcdboot</c> (UEFI), WinRE na partição Recovery (com o <c>reagentc</c> do Windows aplicado), arquivo de resposta nos locais oficiais
/// (<c>Windows\Panther\unattend.xml</c> e <c>Windows\Panther\Unattend\unattend.xml</c>), drivers offline,
/// pacotes MSU, ajustes offline (fuso, 8.3, paginação), <c>$OEM$</c> e bootstrap <c>WinProvision\</c> com <c>robocopy</c>,
/// gatilhos que instalam o WinProvision no primeiro uso (<see cref="WinPeFirstRunHooks"/>)
/// e gravação do carimbo <c>winprovision-media-stamp.json</c>.
/// </summary>
public sealed class WinPePostApplyService : IWinPePostApplyService
{
    private static readonly TimeSpan ToolTimeout = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan RobocopyTimeout = TimeSpan.FromMinutes(30);

    private readonly IProcessRunner _processRunner;
    private readonly IWinPePartitionFileSystem _fileSystem;
    private readonly TimeProvider _timeProvider;
    private readonly string _systemDirectory;

    public WinPePostApplyService(
        IProcessRunner processRunner,
        IWinPePartitionFileSystem? fileSystem = null,
        TimeProvider? timeProvider = null,
        string? systemDirectory = null)
    {
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _fileSystem = fileSystem ?? RealWinPePartitionFileSystem.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _systemDirectory = string.IsNullOrWhiteSpace(systemDirectory)
            ? Environment.SystemDirectory
            : systemDirectory;
    }

    public async Task<OperationResult<WinPePostApplyResult>> ApplyAsync(
        WinPePostApplyRequest request,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Config);
        ArgumentNullException.ThrowIfNull(request.DiskPlan);

        var warnings = new List<string>();
        var windowsRoot = $"{char.ToUpperInvariant(request.WindowsVolumeLetter)}:\\";
        var systemVolume = $"{char.ToUpperInvariant(request.SystemVolumeLetter)}:";
        var windowsDir = Path.Combine(windowsRoot, "Windows");
        var pantherDir = Path.Combine(windowsDir, "Panther");
        var scratchDir = Path.Combine(windowsDir, "Temp");

        // 1. Configurar boot UEFI com bcdboot (obrigatório) e ajustar bootsequence com bcdedit (aviso em falha).
        progress?.Report(new OperationProgress("postapply.boot", 10, "Configurando inicialização UEFI com bcdboot..."));
        var bcdboot = await RunToolAsync(
            "bcdboot.exe",
            [windowsDir, "/s", systemVolume, "/f", "UEFI"],
            ToolTimeout,
            cancellationToken).ConfigureAwait(false);
        if (!bcdboot.IsSuccess)
            return Fail(bcdboot.ErrorCode, $"bcdboot.exe falhou ao tornar o disco inicializável: {bcdboot.Message}", bcdboot.NativeExitCode);

        var bcdedit = await RunToolAsync(
            "bcdedit.exe",
            ["/set", "{fwbootmgr}", "bootsequence", "{bootmgr}"],
            ToolTimeout,
            cancellationToken).ConfigureAwait(false);
        if (!bcdedit.IsSuccess)
            warnings.Add($"Aviso: não foi possível ajustar a sequência de boot UEFI via bcdedit: {bcdedit.Message}");

        // 2. WinRE na partição Recovery.
        progress?.Report(new OperationProgress("postapply.winre", 25, "Configurando ambiente de recuperação (WinRE)..."));
        var winReConfigured = await ConfigureWinReAsync(request, windowsDir, warnings, cancellationToken).ConfigureAwait(false);

        // 3. Copiar arquivo de resposta para os locais oficiais que o Windows usa em specialize/oobeSystem.
        progress?.Report(new OperationProgress("postapply.unattend", 40, "Copiando arquivo de resposta (unattend.xml)..."));
        var answerDestinations = new List<string>();
        if (request.Config.AnswerFile.Mode != WinPeAnswerFileMode.None && !string.IsNullOrWhiteSpace(request.AnswerFilePath))
        {
            if (!_fileSystem.FileExists(request.AnswerFilePath))
            {
                return Fail(
                    OperationErrorCode.PackageNotFound,
                    $"Arquivo de resposta '{request.AnswerFilePath}' não encontrado durante a pós-aplicação.");
            }

            var primaryUnattend = Path.Combine(pantherDir, "unattend.xml");
            var secondaryUnattend = Path.Combine(pantherDir, "Unattend", "unattend.xml");

            await _fileSystem.CopyFileAsync(request.AnswerFilePath, primaryUnattend, cancellationToken).ConfigureAwait(false);
            await _fileSystem.CopyFileAsync(request.AnswerFilePath, secondaryUnattend, cancellationToken).ConfigureAwait(false);

            answerDestinations.Add(primaryUnattend);
            answerDestinations.Add(secondaryUnattend);
        }

        // 4. Injetar drivers offline ($WinPEDriver$) e pacotes MSU ($WinPEPackage$) via DISM.
        progress?.Report(new OperationProgress("postapply.drivers", 55, "Injetando drivers e pacotes offline..."));
        await InjectOfflineDriversAndPackagesAsync(request, windowsRoot, scratchDir, warnings, cancellationToken).ConfigureAwait(false);

        // 5. Copiar $OEM$ e pasta WinProvision\App\ com robocopy.
        progress?.Report(new OperationProgress("postapply.oem", 82, "Copiando arquivos $OEM$ e pasta WinProvision\\App..."));
        var oemResult = await CopyOemAndBootstrapAsync(request, windowsRoot, windowsDir, warnings, cancellationToken).ConfigureAwait(false);
        if (!oemResult.IsSuccess)
            return Fail(oemResult.ErrorCode, oemResult.Message!, oemResult.NativeExitCode);

        // 7. Gravar carimbo de antirreinstalação winprovision-media-stamp.json.
        progress?.Report(new OperationProgress("postapply.stamp", 95, "Gravando carimbo de instalação (winprovision-media-stamp.json)..."));
        var stamp = WinPeRepeatInstallGuard.CreateStamp(
            request.Config.MediaId,
            request.DiskPlan.OsDisk,
            _timeProvider.GetUtcNow());
        var stampPath = Path.Combine(windowsRoot, WinPeMediaStamp.DefaultRelativePath);
        _fileSystem.WriteAllText(stampPath, WinPeConfigSerializer.SerializeMediaStamp(stamp));

        progress?.Report(new OperationProgress("postapply.done", 100, "Pós-aplicação concluída."));
        return OperationResults.Ok(new WinPePostApplyResult(
            BootConfigured: true,
            WinReConfigured: winReConfigured,
            AnswerFileDestinations: answerDestinations,
            MediaStampWritten: true,
            MediaStampPath: stampPath,
            Warnings: warnings));
    }

    private async Task<bool> ConfigureWinReAsync(
        WinPePostApplyRequest request,
        string windowsDir,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        var recoverySourceDir = Path.Combine(windowsDir, "System32", "Recovery");
        var sourceWinRePath = Path.Combine(recoverySourceDir, "winre.wim");

        if (request.Config.Disk.Recovery == WinPeRecoveryMode.None)
        {
            if (_fileSystem.FileExists(sourceWinRePath))
                _fileSystem.DeleteFile(sourceWinRePath);
            return false;
        }

        if (!request.RecoveryVolumeLetter.HasValue)
        {
            warnings.Add("Aviso: a partição Recovery não está disponível; o winre.wim foi mantido em Windows\\System32\\Recovery.");
            return false;
        }

        if (!_fileSystem.FileExists(sourceWinRePath))
        {
            warnings.Add($"Aviso: '{sourceWinRePath}' não encontrado na imagem aplicada; WinRE não foi copiado para a partição Recovery.");
            return false;
        }

        var recoveryRoot = $"{char.ToUpperInvariant(request.RecoveryVolumeLetter.Value)}:\\";
        var targetWinReDir = Path.Combine(recoveryRoot, "Recovery", "WindowsRE");
        var targetWinRePath = Path.Combine(targetWinReDir, "winre.wim");

        _fileSystem.CreateDirectory(targetWinReDir);
        await _fileSystem.CopyFileAsync(sourceWinRePath, targetWinRePath, cancellationToken).ConfigureAwait(false);

        if (!_fileSystem.FileExists(targetWinRePath)
            || _fileSystem.GetFileLength(targetWinRePath) != _fileSystem.GetFileLength(sourceWinRePath))
        {
            warnings.Add("Aviso: falha ao confirmar a cópia de winre.wim na partição Recovery.");
            return false;
        }

        // Método documentado pela Microsoft: o reagentc do Windows recém-aplicado (o WinPE não traz um).
        // O winre.wim original permanece no Windows como reserva.
        var reagentc = Path.Combine(windowsDir, "System32", "reagentc.exe");
        var run = await _processRunner.RunAsync(
            new ProcessRunOptions(
                FileName: reagentc,
                Arguments: ["/setreimage", "/path", targetWinReDir, "/target", windowsDir],
                Timeout: ToolTimeout,
                CloseStandardInput: true,
                OemOutput: true),
            cancellationToken).ConfigureAwait(false);
        if (run.TimedOut || run.ExitCode != 0)
        {
            warnings.Add($"Aviso: reagentc não registrou o WinRE (código {run.ExitCode}).");
            return false;
        }

        return true;
    }

    private async Task InjectOfflineDriversAndPackagesAsync(
        WinPePostApplyRequest request,
        string windowsRoot,
        string scratchDir,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(request.Config.Drivers.RelativePath))
        {
            var driversPath = ResolveMediaSubpath(request.MediaRoot, request.Config.Drivers.RelativePath);
            if (driversPath is not null && _fileSystem.DirectoryExists(driversPath))
            {
                var drvRun = await RunToolAsync(
                    "dism.exe",
                    ["/English", $"/Image:{windowsRoot}", "/Add-Driver", $"/Driver:{driversPath}", "/Recurse"],
                    ToolTimeout,
                    cancellationToken).ConfigureAwait(false);
                if (!drvRun.IsSuccess)
                    warnings.Add($"Aviso: alguns drivers de '{driversPath}' não puderam ser injetados offline: {drvRun.Message}");
            }
        }

        if (!string.IsNullOrWhiteSpace(request.Config.Packages.MsuRelativePath))
        {
            var msuPath = ResolveMediaSubpath(request.MediaRoot, request.Config.Packages.MsuRelativePath);
            if (msuPath is not null && _fileSystem.DirectoryExists(msuPath))
            {
                var msuRun = await RunToolAsync(
                    "dism.exe",
                    ["/English", "/Add-Package", $"/Image:{windowsRoot}", $"/PackagePath:{msuPath}", $"/ScratchDir:{scratchDir}"],
                    ToolTimeout,
                    cancellationToken).ConfigureAwait(false);
                if (!msuRun.IsSuccess)
                    warnings.Add($"Aviso: falha ao adicionar pacotes de '{msuPath}': {msuRun.Message}");
            }
        }
    }

    private async Task<OperationResult> CopyOemAndBootstrapAsync(
        WinPePostApplyRequest request,
        string windowsRoot,
        string windowsDir,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        if (request.Config.Oem.Enabled && !string.IsNullOrWhiteSpace(request.Config.Oem.RelativePath))
        {
            var oemRoot = ResolveMediaSubpath(request.MediaRoot, request.Config.Oem.RelativePath);
            if (oemRoot is not null && _fileSystem.DirectoryExists(oemRoot))
            {
                var copies = new List<(string Source, string Target)>();
                var sysTarget = Path.Combine(oemRoot, "$$");
                if (_fileSystem.DirectoryExists(sysTarget))
                    copies.Add((sysTarget, windowsDir));

                var rootTarget = Path.Combine(oemRoot, "$1");
                if (_fileSystem.DirectoryExists(rootTarget))
                    copies.Add((rootTarget, windowsRoot));

                // As letras do WinPE não são as do Windows instalado: só "C" (o próprio Windows) tem destino certo.
                for (var letter = 'C'; letter <= 'Z'; letter++)
                {
                    var letterFolder = Path.Combine(oemRoot, letter.ToString());
                    if (!_fileSystem.DirectoryExists(letterFolder))
                        continue;

                    if (letter == 'C')
                        copies.Add((letterFolder, windowsRoot));
                    else
                        warnings.Add($"Aviso: '{letterFolder}' não foi copiada; no WinPE a letra {letter}: pode ser outro disco.");
                }

                foreach (var (source, target) in copies)
                {
                    var rc = await RunRobocopyAsync(source, target, extraArgs: null, cancellationToken).ConfigureAwait(false);
                    if (!rc.IsSuccess)
                    {
                        if (request.Config.Oem.FailOnError)
                            return rc;

                        warnings.Add($"Aviso na cópia $OEM$ ('{source}' -> '{target}'): {rc.Message}");
                    }
                }
            }
        }

        // Copia apenas WinProvision\App\ para o Windows instalado quando presente na mídia; WinProvision\WinPE\ nunca vai para o disco.
        var mediaApp = ResolveMediaSubpath(request.MediaRoot, ProvisioningMediaLayout.AppRelativeFolder);
        if (mediaApp is not null && _fileSystem.DirectoryExists(mediaApp))
        {
            var targetApp = Path.Combine(windowsRoot, ProvisioningMediaLayout.InstalledAppRelativeFolder);
            // O primeiro logon executa elevado o que está aqui: só administradores e o sistema escrevem. A pasta de cima
            // também, para ninguém a renomear. Antes da cópia, para os arquivos já nascerem com a permissão.
            var root = Path.Combine(windowsRoot, ProvisioningMediaLayout.RootFolder);
            _fileSystem.CreateDirectory(root);
            var secured = await RunToolAsync("icacls.exe",
                [root, "/inheritance:r", "/grant:r", "*S-1-5-18:(OI)(CI)F", "*S-1-5-32-544:(OI)(CI)F", "*S-1-5-32-545:(OI)(CI)RX"],
                TimeSpan.FromMinutes(5), cancellationToken).ConfigureAwait(false);
            if (!secured.IsSuccess)
                return OperationResult.Fail(secured.ErrorCode, $"Não foi possível proteger a pasta '{root}': {secured.Message}", secured.NativeExitCode);

            var rc = await RunRobocopyAsync(
                mediaApp,
                targetApp,
                extraArgs: null,
                cancellationToken).ConfigureAwait(false);

            // Sem a pasta o Windows novo ficaria sem o que foi pedido: a instalação falha.
            if (!rc.IsSuccess)
            {
                return OperationResult.Fail(
                    rc.ErrorCode,
                    $"Falha ao copiar a pasta {ProvisioningMediaLayout.AppRelativeFolder} para '{targetApp}': {rc.Message}",
                    rc.NativeExitCode);
            }

            try
            {
                await WinPeFirstRunHooks.InstallAsync(_fileSystem, windowsRoot, cancellationToken).ConfigureAwait(false);
                await KeepStartClosedOnFirstLogonAsync(windowsRoot, warnings, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
            {
                return OperationResult.Fail(
                    OperationErrorCode.Unknown,
                    $"Não foi possível preparar a instalação do WinProvision no primeiro logon: {ex.Message}");
            }
        }

        return OperationResult.Ok();
    }

    // Grava StartShownOnUpgrade no perfil Default, de onde as contas novas o copiam; o primeiro logon o apaga. Se o valor já
    // está lá, é de quem montou a imagem: nem é regravado nem, sem o marcador, apagado. Falhar aqui não para a instalação.
    private async Task KeepStartClosedOnFirstLogonAsync(string windowsRoot, List<string> warnings, CancellationToken cancellationToken)
    {
        var hive = Path.Combine(windowsRoot, "Users", "Default", "NTUSER.DAT");
        if (!_fileSystem.FileExists(hive))
            return;

        const string warning = "Aviso: o menu Iniciar pode abrir sobre a tela de preparação";
        var loaded = await RunToolAsync("reg.exe", ["load", WinPeFirstRunHooks.DefaultHiveMount, hive], ToolTimeout, cancellationToken)
            .ConfigureAwait(false);
        if (!loaded.IsSuccess)
        {
            warnings.Add($"{warning}: {loaded.Message}");
            return;
        }

        try
        {
            var key = $@"{WinPeFirstRunHooks.DefaultHiveMount}\{WinPeFirstRunHooks.StartShownKey}";
            var query = await RunToolAsync("reg.exe", ["query", key, "/v", WinPeFirstRunHooks.StartShownValue], ToolTimeout,
                cancellationToken).ConfigureAwait(false);
            if (query.IsSuccess)
                return;

            // 1 é "não encontrado"; outra falha não prova que o valor não existe.
            if (query.NativeExitCode != 1)
            {
                warnings.Add($"{warning}: {query.Message}");
                return;
            }

            // O marcador antes do valor: uma interrupção entre os dois não deixa um valor que ninguém apaga.
            // Sem o marcador o valor não é gravado.
            try
            {
                _fileSystem.WriteAllText(
                    Path.Combine(windowsRoot, "Windows", "Setup", "Scripts", WinPeFirstRunHooks.StartMarkerFileName), "");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"{warning}: {ex.Message}");
                return;
            }

            var added = await RunToolAsync("reg.exe",
                ["add", key, "/v", WinPeFirstRunHooks.StartShownValue, "/t", "REG_DWORD", "/d", "1", "/f"], ToolTimeout,
                cancellationToken).ConfigureAwait(false);
            if (!added.IsSuccess)
                warnings.Add($"{warning}: {added.Message}");
        }
        finally
        {
            var unloaded = await RunToolAsync("reg.exe", ["unload", WinPeFirstRunHooks.DefaultHiveMount], ToolTimeout,
                CancellationToken.None).ConfigureAwait(false);
            if (!unloaded.IsSuccess)
                warnings.Add($"Aviso: o perfil Default do Windows aplicado não foi descarregado: {unloaded.Message}");
        }
    }

    private async Task<OperationResult> RunRobocopyAsync(
        string source,
        string target,
        IReadOnlyList<string>? extraArgs,
        CancellationToken cancellationToken)
    {
        var args = new List<string>
        {
            source,
            target,
            "/E",
            "/XX",
            "/COPY:DAT",
            // Arquivos de uma ISO chegam somente leitura, e o SetupComplete.cmd do $OEM$ ainda é regravado.
            "/A-:R",
            "/DCOPY:DAT",
            "/R:2",
            "/W:5",
            "/MT:8",
            "/NFL",
            "/NDL",
            "/NJH",
            "/NJS",
            "/NP",
        };
        if (extraArgs is not null)
            args.AddRange(extraArgs);

        var run = await _processRunner.RunAsync(
            new ProcessRunOptions(
                FileName: Path.Combine(_systemDirectory, "robocopy.exe"),
                Arguments: args,
                Timeout: RobocopyTimeout,
                CloseStandardInput: true,
                OemOutput: true),
            cancellationToken).ConfigureAwait(false);

        if (run.TimedOut)
            return OperationResult.Fail(OperationErrorCode.Timeout, $"robocopy.exe excedeu o tempo limite copiando '{source}'.");

        // Convenção oficial do robocopy: códigos 0..7 indicam sucesso; >= 8 indicam erro.
        if (run.ExitCode >= 8 || run.ExitCode < 0)
        {
            return OperationResult.Fail(
                OperationErrorCode.ProcessNonZeroExit,
                $"robocopy.exe retornou código {run.ExitCode} para '{source}': {WinPeToolOutput.Summarize(run)}",
                run.ExitCode);
        }

        return OperationResult.Ok();
    }

    private async Task<OperationResult> RunToolAsync(
        string toolFileName,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var run = await _processRunner.RunAsync(
            new ProcessRunOptions(
                FileName: Path.Combine(_systemDirectory, toolFileName),
                Arguments: arguments,
                Timeout: timeout,
                CloseStandardInput: true,
                OemOutput: true),
            cancellationToken).ConfigureAwait(false);

        if (run.TimedOut)
            return OperationResult.Fail(OperationErrorCode.Timeout, $"'{toolFileName}' excedeu o tempo limite.");

        if (run.ExitCode != 0)
        {
            return OperationResult.Fail(
                OperationErrorCode.ProcessNonZeroExit,
                $"'{toolFileName}' retornou código {run.ExitCode}: {WinPeToolOutput.Summarize(run)}",
                run.ExitCode);
        }

        return OperationResult.Ok();
    }

    private static WinPeDiskPartitionEntry? FindPartitionByRoot(
        WinPeDiskProbeSnapshot snapshot,
        int diskNumber,
        string normalizedRoot)
    {
        var disk = snapshot.Disks.FirstOrDefault(d => d.DiskNumber == diskNumber);
        return disk?.Partitions?.FirstOrDefault(p =>
            string.Equals(WinPeDiskSelector.NormalizeVolumeRoot(p.VolumeRoot), normalizedRoot, StringComparison.OrdinalIgnoreCase));
    }

    private static string? ResolveMediaSubpath(string mediaRoot, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(mediaRoot) || string.IsNullOrWhiteSpace(relativePath))
            return null;

        var normalizedRoot = Path.GetFullPath(mediaRoot);
        if (!normalizedRoot.EndsWith(Path.DirectorySeparatorChar))
            normalizedRoot += Path.DirectorySeparatorChar;

        var combined = Path.GetFullPath(Path.Combine(normalizedRoot, relativePath.Replace('/', '\\')));
        return combined.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase) ? combined : null;
    }

    private static OperationResult<WinPePostApplyResult> Fail(OperationErrorCode code, string message, int? exitCode = null) =>
        OperationResults.Fail<WinPePostApplyResult>(code, message, exitCode);
}
