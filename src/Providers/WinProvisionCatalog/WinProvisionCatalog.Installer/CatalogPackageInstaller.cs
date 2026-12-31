// Referência de códigos de retorno e fluxo de instalação: microsoft/winget-cli (MIT),
// commit 3cd30920bb9b603bf350f92ec8578a9be9d68543 — ManifestCommon.cpp (GetDefaultKnownReturnCodes) e InstallFlow.cpp.
// Ver THIRD-PARTY-NOTICES.md.

using System.ComponentModel;
using System.Net;
using WinProvision.Contracts.Download;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Core.Tools;

namespace WinProvision.Providers.WinProvisionCatalog.Installer;

/// <summary>
/// Especialista de instalação direta de pacotes do catálogo v3:
/// download verificado por SHA-256 via <see cref="IDownloadService"/>, revalidação de hash em disco antes da execução,
/// extração segura de ZIP, elevação exclusiva via <see cref="IElevationService"/>, execução sem <c>cmd.exe</c>,
/// interpretação de códigos de sucesso/reinício e conferência no registro ARP.
/// </summary>
public sealed class CatalogPackageInstaller
{
    public static readonly TimeSpan DefaultInstallTimeout = TimeSpan.FromMinutes(30);

    private const string Stage = "catalog.installer";
    private const int MsiAlreadyInstalledCode = 1638;
    private const int MsixAlreadyInstalledCode = unchecked((int)0x80073CFB);

    private readonly IDownloadService _downloadService;
    private readonly IProcessRunner _processRunner;
    private readonly IElevationService _elevationService;
    private readonly IInstalledProductVerifier _productVerifier;
    private readonly SafeZipExtractor _zipExtractor;

    public CatalogPackageInstaller(
        IDownloadService downloadService,
        IProcessRunner processRunner,
        IElevationService elevationService,
        IInstalledProductVerifier? productVerifier = null,
        SafeZipExtractor? zipExtractor = null)
    {
        _downloadService = downloadService ?? throw new ArgumentNullException(nameof(downloadService));
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _elevationService = elevationService ?? throw new ArgumentNullException(nameof(elevationService));
        _productVerifier = productVerifier ?? new RegistryProductVerifier();
        _zipExtractor = zipExtractor ?? new SafeZipExtractor();
    }

    public async Task<CatalogInstallResult> InstallAsync(
        CatalogInstallRequest request,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Installer);

        var installer = request.Installer;

        if (!installer.Installable)
        {
            return Fallback(
                OperationErrorCode.NotSupported,
                installer.UninstallableReason ?? "Instalador marcado como não instalável no catálogo.");
        }

        var rawType = NormalizeToken(installer.Type);
        var nestedType = NormalizeToken(installer.NestedType);

        if (rawType == "zip" && nestedType.Length == 0)
        {
            return Fallback(
                OperationErrorCode.NotSupported,
                "Arquivo ZIP sem nestedType definido; delegando ao WinGet.");
        }

        var effectiveType = rawType == "zip" ? nestedType : rawType;

        if (IsWinGetDelegatedType(effectiveType))
        {
            return Fallback(
                OperationErrorCode.NotSupported,
                $"Tipo de instalador '{effectiveType}' delegado à reserva do WinGet.");
        }

        if (!IsSupportedDirectType(effectiveType))
        {
            return Fallback(
                OperationErrorCode.NotSupported,
                $"Tipo de instalador '{effectiveType}' não suportado diretamente; delegando ao WinGet.");
        }

        if (rawType == "zip" && (installer.NestedFiles.Count == 0 || string.IsNullOrWhiteSpace(installer.NestedFiles[0].RelativeFilePath)))
        {
            return Fallback(
                OperationErrorCode.NotSupported,
                "Instalador ZIP sem nestedFiles declarado; delegando ao WinGet.");
        }

        var elevationPolicy = NormalizeToken(installer.Elevation);
        if (elevationPolicy == "required" && !request.IsElevationAllowed)
        {
            return Fallback(
                OperationErrorCode.ElevationRequired,
                $"O instalador de '{request.PackageId}' exige elevação e o contexto atual ({request.Phase}) não é elevado; delegando ao WinGet.");
        }

        if (!TryValidateDownloadUri(installer.Url, request.AllowLoopbackHttp, out var downloadUri))
        {
            return Fallback(
                OperationErrorCode.InvalidArgument,
                $"URL de download inválida ou insegura no catálogo: '{installer.Url}'.");
        }

        if (!FileHashing.IsSha256Hex(installer.Sha256))
        {
            return Fallback(
                OperationErrorCode.InvalidArgument,
                "SHA-256 do instalador ausente ou inválido no catálogo.");
        }

        var expectedSha256 = installer.Sha256.ToLowerInvariant();

        if (!CommandLineSplitter.TryCombine(
            installer.SilentArgs,
            installer.CustomArgs,
            request.ProfileCustomArgs,
            out var installerArgs,
            out var argError))
        {
            return Fallback(OperationErrorCode.InvalidArgument, argError);
        }

        var workDir = CreateDedicatedWorkDirectory(request.DownloadDirectory);
        var downloadPath = Path.Combine(workDir, BuildSafeDownloadFileName(rawType));

        try
        {
            progress?.Report(new OperationProgress(Stage, Message: $"Baixando {request.PackageId} ({request.Version})..."));

            var downloadResult = await _downloadService.DownloadAsync(
                new DownloadRequest(downloadUri!, downloadPath, expectedSha256, request.ExpectedSizeBytes),
                progress,
                cancellationToken).ConfigureAwait(false);

            if (cancellationToken.IsCancellationRequested || downloadResult.Status == OperationStatus.Cancelled)
            {
                return new CatalogInstallResult
                {
                    Status = CatalogInstallStatus.Cancelled,
                    StartedInstaller = false,
                    FallbackAllowed = false,
                    ErrorCode = OperationErrorCode.Cancelled,
                    Reason = $"Download de '{request.PackageId}' cancelado."
                };
            }

            if (!downloadResult.IsSuccess)
            {
                return Fallback(
                    downloadResult.ErrorCode == OperationErrorCode.None ? OperationErrorCode.NetworkUnavailable : downloadResult.ErrorCode,
                    downloadResult.Message ?? $"Falha no download de '{request.PackageId}'.");
            }

            if (!File.Exists(downloadPath))
            {
                return Fallback(
                    OperationErrorCode.HashMismatch,
                    $"O arquivo baixado não existe no caminho esperado: '{downloadPath}'.");
            }

            var actualSha256 = await FileHashing.Sha256FileAsync(downloadPath, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                return Fallback(
                    OperationErrorCode.HashMismatch,
                    $"SHA-256 do arquivo local diverge do catálogo. Esperado {expectedSha256}, obtido {actualSha256}.");
            }

            var payloadPath = downloadPath;
            if (rawType == "zip")
            {
                var extractRoot = Path.Combine(workDir, "extracted");
                var extractResult = _zipExtractor.Extract(downloadPath, extractRoot);
                if (!extractResult.IsSuccess)
                {
                    return Fallback(
                        OperationErrorCode.InvalidArgument,
                        extractResult.ErrorMessage ?? "Falha na extração segura do arquivo ZIP.");
                }

                if (!SafeZipExtractor.TryResolveNestedFile(
                    extractRoot,
                    installer.NestedFiles[0].RelativeFilePath,
                    out var nestedPath,
                    out var nestedError))
                {
                    return Fallback(OperationErrorCode.InvalidArgument, nestedError);
                }

                payloadPath = nestedPath;
            }

            var (targetFileName, targetArguments) = BuildInvocation(effectiveType, payloadPath, installerArgs);

            if (elevationPolicy == "required")
            {
                var prepared = await _elevationService.PrepareAsync(targetFileName, targetArguments, cancellationToken)
                    .ConfigureAwait(false);

                if (!prepared.IsSuccess || prepared.Value is null)
                {
                    var isCancelled = cancellationToken.IsCancellationRequested
                        || prepared.Status == OperationStatus.Cancelled
                        || prepared.ErrorCode == OperationErrorCode.Cancelled;

                    return new CatalogInstallResult
                    {
                        Status = isCancelled ? CatalogInstallStatus.Cancelled : CatalogInstallStatus.Failed,
                        StartedInstaller = false,
                        FallbackAllowed = false,
                        ErrorCode = isCancelled
                            ? OperationErrorCode.Cancelled
                            : (prepared.ErrorCode == OperationErrorCode.None ? OperationErrorCode.ElevationRequired : prepared.ErrorCode),
                        Reason = prepared.Message ?? "Elevação recusada ou indisponível; instalação abortada sem reserva."
                    };
                }

                targetFileName = prepared.Value.FileName;
                targetArguments = prepared.Value.Arguments;
            }

            progress?.Report(new OperationProgress(Stage, Message: $"Instalando {request.PackageId} ({request.Version})..."));

            ProcessRunResult runResult;
            try
            {
                runResult = await _processRunner.RunAsync(
                    new ProcessRunOptions(
                        targetFileName,
                        targetArguments,
                        WorkingDirectory: Path.GetDirectoryName(payloadPath),
                        Timeout: request.ProcessTimeout ?? DefaultInstallTimeout,
                        CloseStandardInput: true),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new CatalogInstallResult
                {
                    Status = CatalogInstallStatus.Cancelled,
                    StartedInstaller = true,
                    FallbackAllowed = false,
                    ErrorCode = OperationErrorCode.Cancelled,
                    Reason = $"Instalação de '{request.PackageId}' cancelada durante a execução.",
                    ExecutedFileName = targetFileName,
                    ExecutedArguments = targetArguments
                };
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
            {
                return new CatalogInstallResult
                {
                    Status = CatalogInstallStatus.Failed,
                    StartedInstaller = false,
                    FallbackAllowed = true,
                    ErrorCode = OperationErrorCode.ProcessLaunchFailed,
                    Reason = $"Não foi possível iniciar o instalador '{targetFileName}': {ex.Message}",
                    ExecutedFileName = targetFileName,
                    ExecutedArguments = targetArguments
                };
            }

            if (runResult.TimedOut)
            {
                return new CatalogInstallResult
                {
                    Status = CatalogInstallStatus.Failed,
                    StartedInstaller = true,
                    FallbackAllowed = false,
                    ErrorCode = OperationErrorCode.Timeout,
                    Reason = $"Tempo limite excedido ao instalar '{request.PackageId}'.",
                    ExecutedFileName = targetFileName,
                    ExecutedArguments = targetArguments
                };
            }

            return EvaluateProcessOutcome(
                request,
                installer,
                effectiveType,
                runResult.ExitCode,
                targetFileName,
                targetArguments);
        }
        finally
        {
            TryDeleteDirectory(workDir);
        }
    }

    private CatalogInstallResult EvaluateProcessOutcome(
        CatalogInstallRequest request,
        CatalogInstallerCandidate installer,
        string effectiveType,
        int exitCode,
        string executedFileName,
        IReadOnlyList<string> executedArguments)
    {
        // UAC recusado: não há reserva nem nova tentativa, que pediriam administrador outra vez.
        if (ElevatorCommandLine.IsRefusal(executedFileName, exitCode))
        {
            return new CatalogInstallResult
            {
                Status = CatalogInstallStatus.Failed,
                StartedInstaller = false,
                FallbackAllowed = false,
                ErrorCode = OperationErrorCode.ElevationRequired,
                ExitCode = exitCode,
                Reason = "Elevação recusada ou indisponível; instalação abortada sem reserva.",
                ExecutedFileName = executedFileName,
                ExecutedArguments = executedArguments
            };
        }

        var isExplicitSuccess = exitCode == 0 || installer.SuccessCodes.Contains(exitCode);
        var isRebootRequired = !isExplicitSuccess
            && (installer.RebootCodes.Contains(exitCode) || IsDefaultRebootCode(effectiveType, exitCode));

        if (!isExplicitSuccess && !isRebootRequired)
        {
            var reason = exitCode switch
            {
                MsiAlreadyInstalledCode or MsixAlreadyInstalledCode =>
                    $"O instalador de '{request.PackageId}' retornou código AlreadyInstalled ({exitCode}).",
                _ => $"O instalador de '{request.PackageId}' terminou com código {exitCode}."
            };

            return new CatalogInstallResult
            {
                Status = CatalogInstallStatus.Failed,
                StartedInstaller = true,
                FallbackAllowed = false,
                ErrorCode = OperationErrorCode.ProcessNonZeroExit,
                ExitCode = exitCode,
                Reason = reason,
                ExecutedFileName = executedFileName,
                ExecutedArguments = executedArguments
            };
        }

        if (isRebootRequired)
        {
            return new CatalogInstallResult
            {
                Status = CatalogInstallStatus.RebootRequired,
                StartedInstaller = true,
                FallbackAllowed = false,
                ErrorCode = OperationErrorCode.None,
                ExitCode = exitCode,
                Reason = $"Instalação de '{request.PackageId}' concluída com reinicialização necessária (código {exitCode}).",
                ExecutedFileName = executedFileName,
                ExecutedArguments = executedArguments
            };
        }

        if (HasArpVerificationCriteria(installer))
        {
            var effectiveScope = ResolveEffectiveScope(installer.Scope, request.RequestedScope);
            if (!_productVerifier.IsInstalled(installer.ProductCode, installer.UpgradeCode, installer.DisplayName, effectiveScope))
            {
                return new CatalogInstallResult
                {
                    Status = CatalogInstallStatus.Failed,
                    StartedInstaller = true,
                    FallbackAllowed = false,
                    ErrorCode = OperationErrorCode.RegistryError,
                    ExitCode = exitCode,
                    Reason = $"O instalador de '{request.PackageId}' retornou código {exitCode}, mas a entrada esperada no registro ARP não foi encontrada.",
                    ExecutedFileName = executedFileName,
                    ExecutedArguments = executedArguments
                };
            }
        }

        return new CatalogInstallResult
        {
            Status = CatalogInstallStatus.Success,
            StartedInstaller = true,
            FallbackAllowed = false,
            ErrorCode = OperationErrorCode.None,
            ExitCode = exitCode,
            Reason = $"Instalação de '{request.PackageId}' concluída com sucesso.",
            ExecutedFileName = executedFileName,
            ExecutedArguments = executedArguments
        };
    }

    private static (string FileName, IReadOnlyList<string> Arguments) BuildInvocation(
        string effectiveType,
        string payloadPath,
        IReadOnlyList<string> installerArgs)
    {
        if (effectiveType is "msi" or "wix")
        {
            var msiexecPath = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
            var args = new List<string>(2 + installerArgs.Count) { "/i", payloadPath };
            args.AddRange(installerArgs);
            return (msiexecPath, args);
        }

        return (payloadPath, installerArgs);
    }

    private static bool HasArpVerificationCriteria(CatalogInstallerCandidate installer) =>
        !string.IsNullOrWhiteSpace(installer.ProductCode)
        || !string.IsNullOrWhiteSpace(installer.UpgradeCode)
        || !string.IsNullOrWhiteSpace(installer.DisplayName);

    private static PackageScope ResolveEffectiveScope(string? installerScope, PackageScope requestedScope) =>
        NormalizeToken(installerScope) switch
        {
            "machine" => PackageScope.Machine,
            "user" => PackageScope.User,
            _ => requestedScope
        };

    private static bool IsWinGetDelegatedType(string effectiveType) =>
        effectiveType is "portable" or "msix" or "appx" or "msixbundle" or "appxbundle" or "font" or "pwa";

    private static bool IsSupportedDirectType(string effectiveType) =>
        effectiveType is "exe" or "inno" or "nullsoft" or "burn" or "msi" or "wix";

    private static bool IsDefaultRebootCode(string effectiveType, int exitCode) =>
        effectiveType switch
        {
            "msi" or "wix" or "burn" => exitCode is 1641 or 3010,
            "inno" => exitCode is 8 or 3010,
            _ => false
        };

    private static bool TryValidateDownloadUri(string? rawUrl, bool allowLoopbackHttp, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(rawUrl))
            return false;

        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var parsed) || !parsed.IsAbsoluteUri)
            return false;

        if (!string.IsNullOrEmpty(parsed.UserInfo) || string.IsNullOrWhiteSpace(parsed.Host))
            return false;

        if (string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            uri = parsed;
            return true;
        }

#if DEBUG
        if (allowLoopbackHttp
            && string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && IsLoopbackHost(parsed))
        {
            uri = parsed;
            return true;
        }
#else
        _ = allowLoopbackHttp;
#endif

        return false;
    }

#if DEBUG
    private static bool IsLoopbackHost(Uri uri)
    {
        var host = uri.DnsSafeHost;
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
            return true;

        return IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip);
    }
#endif

    private static string CreateDedicatedWorkDirectory(string? configuredRoot)
    {
        var root = string.IsNullOrWhiteSpace(configuredRoot)
            ? Path.Combine(Path.GetTempPath(), "WinProvisionCatalog")
            : configuredRoot;

        var dir = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string BuildSafeDownloadFileName(string rawType) =>
        rawType switch
        {
            "msi" or "wix" => "installer.msi",
            "zip" => "package.zip",
            _ => "installer.exe"
        };

    private static CatalogInstallResult Fallback(OperationErrorCode errorCode, string reason) =>
        new()
        {
            Status = CatalogInstallStatus.FallbackToWinGet,
            StartedInstaller = false,
            FallbackAllowed = true,
            ErrorCode = errorCode,
            Reason = reason
        };

    private static string NormalizeToken(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim().ToLowerInvariant();

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
