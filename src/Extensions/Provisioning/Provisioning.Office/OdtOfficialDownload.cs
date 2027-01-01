using WinProvision.Contracts.Operations;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Core.Security;

namespace WinProvision.Providers.Provisioning.Office;

/// <summary>Obtém o <c>setup.exe</c> do ODT direto da Microsoft, sem WinGet.</summary>
public interface IOdtOfficialDownload
{
    /// <summary>Caminho do <c>setup.exe</c> verificado.</summary>
    Task<OperationResult<string>> DownloadAsync(
        IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default);
}

/// <summary>
/// Fallback quando o WinGet não entrega o ODT. A URL não tem hash fixo, então a confiança vem de: HTTPS com destino final
/// em <c>download.microsoft.com</c>, limite de tamanho e assinatura Authenticode da Microsoft conferida no instalador
/// antes de executá-lo e de novo no <c>setup.exe</c> extraído.
/// </summary>
public sealed class OdtOfficialDownload(
    IProcessRunner processRunner,
    IElevationService? elevation = null,
    HttpMessageHandler? handler = null,
    string? targetDirectory = null,
    Func<string, bool>? isTrusted = null) : IOdtOfficialDownload
{
    public const long MaxInstallerBytes = 64L * 1024 * 1024;
    public const string Host = MicrosoftDownload.Host;

    public static Uri Url { get; } = new(
        "https://download.microsoft.com/download/6c1eeb25-cf8b-41d9-8d0d-cc1dbc032140/officedeploymenttool_20430-20146.exe");

    private static readonly TimeSpan ExtractTimeout = TimeSpan.FromMinutes(5);

    private readonly IProcessRunner _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
    private readonly string _target = targetDirectory ?? DefaultDirectory;
    private readonly Func<string, bool> _isTrusted =
        isTrusted ?? (path => AuthenticodeVerifier.IsSignedBy(path, "Microsoft Corporation"));

    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinProvision", "OfficeDeploymentTool");

    public async Task<OperationResult<string>> DownloadAsync(
        IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var work = Path.Combine(_target, "download-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(work);
            var installer = Path.Combine(work, "officedeploymenttool.exe");
            progress?.Report(new OperationProgress("odt-download", Message: "Baixando o Office Deployment Tool da Microsoft."));
            var fetched = await MicrosoftDownload
                .FetchAsync(Url, installer, MaxInstallerBytes, "o ODT", handler, cancellationToken)
                .ConfigureAwait(false);
            if (!fetched.IsSuccess)
                return OperationResults.Fail<string>(fetched.ErrorCode, fetched.Message!);
            if (!_isTrusted(installer))
                return Fail(OperationErrorCode.HashMismatch, "O instalador baixado não tem assinatura válida da Microsoft.");

            var extract = Path.Combine(work, "extract");
            string fileName = installer;
            IReadOnlyList<string> arguments = ["/quiet", $"/extract:{extract}"];
            if (elevation is not null)
            {
                var prepared = await elevation.PrepareAsync(fileName, arguments, cancellationToken).ConfigureAwait(false);
                if (prepared.Value is null)
                    return Fail(prepared.ErrorCode, prepared.Message ?? "Elevação exigida.");
                (fileName, arguments) = (prepared.Value.FileName, prepared.Value.Arguments);
            }

            var run = await _processRunner
                .RunAsync(new ProcessRunOptions(fileName, arguments, Timeout: ExtractTimeout), cancellationToken)
                .ConfigureAwait(false);
            if (run.TimedOut)
                return Fail(OperationErrorCode.Timeout, "A extração do ODT excedeu o tempo limite.");
            if (ElevatorCommandLine.IsRefusal(fileName, run.ExitCode))
                return Fail(OperationErrorCode.ElevationRequired, "a permissão de administrador não foi concedida.");
            if (run.ExitCode != 0)
                return Fail(OperationErrorCode.ProcessNonZeroExit, $"Falha ao extrair o ODT (código {run.ExitCode}).");

            var extracted = Path.Combine(extract, "setup.exe");
            if (!File.Exists(extracted) || !_isTrusted(extracted))
                return Fail(OperationErrorCode.HashMismatch, "O setup.exe extraído não tem assinatura válida da Microsoft.");

            var setup = Path.Combine(_target, "setup.exe");
            File.Move(extracted, setup, overwrite: true);
            return OperationResults.Ok(setup);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Fail(OperationErrorCode.Unknown, $"Falha de E/S ao obter o ODT: {ex.Message}");
        }
        finally
        {
            await DeleteAsync(work).ConfigureAwait(false);
        }
    }

    // O instalador recém-executado pode seguir preso por instantes (antivírus): tenta de novo antes de desistir.
    private static async Task DeleteAsync(string directory)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (Directory.Exists(directory))
                    Directory.Delete(directory, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(500, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private static OperationResult<string> Fail(OperationErrorCode code, string message) =>
        OperationResults.Fail<string>(code, message);
}
