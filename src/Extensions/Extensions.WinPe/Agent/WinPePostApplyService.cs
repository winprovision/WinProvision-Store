using System.Globalization;
using WinProvision.Contracts.Operations;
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

        // 5. Aplicar ajustes offline (fuso horário, nomes 8.3 e arquivo de paginação).
        progress?.Report(new OperationProgress("postapply.tweaks", 70, "Aplicando ajustes offline do sistema..."));
        await ApplyOfflineSettingsAsync(request, windowsRoot, windowsDir, warnings, cancellationToken).ConfigureAwait(false);

        // 6. Copiar $OEM$ e pasta WinProvision\ com robocopy.
        progress?.Report(new OperationProgress("postapply.oem", 82, "Copiando arquivos $OEM$ e bootstrap do WinProvision..."));
        var oemResult = await CopyOemAndBootstrapAsync(request, windowsRoot, windowsDir, warnings, cancellationToken).ConfigureAwait(false);
        if (!oemResult.IsSuccess)
            return Fail(oemResult.ErrorCode, oemResult.Message!, oemResult.NativeExitCode);
        if (request.Config.Bootstrap.IncludeWinProvision)
            await WinPeFirstRunHooks.InstallAsync(_fileSystem, windowsRoot, warnings, cancellationToken).ConfigureAwait(false);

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

    private async Task ApplyOfflineSettingsAsync(
        WinPePostApplyRequest request,
        string windowsRoot,
        string windowsDir,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(request.Config.Locale.TimeZone))
        {
            var tzRun = await RunToolAsync(
                "dism.exe",
                ["/English", $"/Image:{windowsRoot}", $"/Set-TimeZone:{request.Config.Locale.TimeZone}"],
                ToolTimeout,
                cancellationToken).ConfigureAwait(false);
            if (!tzRun.IsSuccess)
                warnings.Add($"Aviso: não foi possível configurar o fuso horário '{request.Config.Locale.TimeZone}': {tzRun.Message}");
        }

        var systemHivePath = Path.Combine(windowsDir, "System32", "config", "SYSTEM");

        if (request.Config.Disk.Disable8Dot3Names)
        {
            var winDrive = $"{char.ToUpperInvariant(request.WindowsVolumeLetter)}:";
            await RunToolAsync("fsutil.exe", ["8dot3name", "set", winDrive, "1"], ToolTimeout, cancellationToken).ConfigureAwait(false);
            await RunToolAsync("fsutil.exe", ["8dot3name", "strip", "/s", "/f", windowsRoot], ToolTimeout, cancellationToken).ConfigureAwait(false);

            var loadRun = await RunToolAsync("reg.exe", ["LOAD", @"HKLM\WP_MOUNT", systemHivePath], ToolTimeout, cancellationToken).ConfigureAwait(false);
            if (loadRun.IsSuccess)
            {
                try
                {
                    var addRun = await RunToolAsync(
                        "reg.exe",
                        ["ADD", @"HKLM\WP_MOUNT\ControlSet001\Control\FileSystem", "/v", "NtfsDisable8dot3NameCreation", "/t", "REG_DWORD", "/d", "1", "/f"],
                        ToolTimeout,
                        cancellationToken).ConfigureAwait(false);
                    if (!addRun.IsSuccess)
                        warnings.Add($"Aviso: não foi possível desativar nomes 8.3 no registro offline: {addRun.Message}");
                }
                finally
                {
                    await RunToolAsync("reg.exe", ["UNLOAD", @"HKLM\WP_MOUNT"], ToolTimeout, CancellationToken.None).ConfigureAwait(false);
                }
            }
        }

        if (request.Config.Disk.PagingFile.Mode != WinPePagingFileMode.Automatic)
        {
            var loadRun = await RunToolAsync("reg.exe", ["LOAD", @"HKLM\WP_MOUNT", systemHivePath], ToolTimeout, cancellationToken).ConfigureAwait(false);
            if (loadRun.IsSuccess)
            {
                try
                {
                    var regArgs = new List<string>
                    {
                        "ADD",
                        @"HKLM\WP_MOUNT\ControlSet001\Control\Session Manager\Memory Management",
                        "/v", "PagingFiles",
                        "/t", "REG_MULTI_SZ",
                        "/f",
                    };
                    if (request.Config.Disk.PagingFile.Mode == WinPePagingFileMode.Custom)
                    {
                        var val = string.Create(
                            CultureInfo.InvariantCulture,
                            $@"C:\pagefile.sys {request.Config.Disk.PagingFile.InitialMb} {request.Config.Disk.PagingFile.MaximumMb}");
                        regArgs.Add("/d");
                        regArgs.Add(val);
                    }

                    var addRun = await RunToolAsync("reg.exe", regArgs, ToolTimeout, cancellationToken).ConfigureAwait(false);
                    if (!addRun.IsSuccess)
                        warnings.Add($"Aviso: não foi possível configurar o arquivo de paginação offline: {addRun.Message}");
                }
                finally
                {
                    await RunToolAsync("reg.exe", ["UNLOAD", @"HKLM\WP_MOUNT"], ToolTimeout, CancellationToken.None).ConfigureAwait(false);
                }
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

        if (request.Config.Bootstrap.IncludeWinProvision)
        {
            var mediaWinProvision = ResolveMediaSubpath(request.MediaRoot, WinPeConfigLoader.WinProvisionFolderName);
            if (mediaWinProvision is not null && _fileSystem.DirectoryExists(mediaWinProvision))
            {
                var targetWinProvision = Path.Combine(windowsRoot, WinPeConfigLoader.WinProvisionFolderName);
                // Exclui winpe-config.json para não copiar eventuais senhas em texto claro (proxy/SMB) para o disco instalado.
                var rc = await RunRobocopyAsync(
                    mediaWinProvision,
                    targetWinProvision,
                    extraArgs: ["/XF", WinPeAutonomousConfig.DefaultFileName],
                    cancellationToken).ConfigureAwait(false);

                if (!rc.IsSuccess)
                    warnings.Add($"Aviso na cópia da pasta WinProvision para '{targetWinProvision}': {rc.Message}");
            }
        }

        return OperationResult.Ok();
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
