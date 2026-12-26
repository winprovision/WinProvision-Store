using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Process;
using WinProvision.Core.Tools;

namespace WinProvision.Extensions.WinPe;

/// <summary>
/// Baixa o ESD com o <c>aria2c</c> verificado e confere o hash do catálogo.
/// </summary>
/// <remarks>
/// Não usa o <c>IDownloadService</c>, que exige HTTPS e SHA-256: a Microsoft entrega o ESD por HTTP e, na 24H2, só publica SHA-1.
/// </remarks>
public sealed partial class WindowsImageDownloader : IWindowsImageDownloader
{
    private const string Aria2ToolName = "aria2";
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromHours(12);

    private readonly IToolLocator _tools;
    private readonly IProcessRunner _runner;

    public WindowsImageDownloader(IToolLocator tools, IProcessRunner runner)
    {
        _tools = tools ?? throw new ArgumentNullException(nameof(tools));
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
    }

    public async Task<OperationResult<string>> DownloadAsync(
        WindowsImage image,
        string directory,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(image);

        if (!WindowsImageSource.IsTrusted(image.Source)
            || !WindowsImageSource.IsSafeFileName(image.FileName)
            || !WindowsImageSource.IsHash(image.Hash))
            return Fail(OperationErrorCode.InvalidArgument, "A imagem não veio de um catálogo válido da Microsoft.");
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory))
            return Fail(OperationErrorCode.InvalidArgument, "Informe o caminho absoluto do diretório de destino.");

        var destination = Path.Combine(directory, image.FileName);
        var partial = destination + ".partial";

        try
        {
            Directory.CreateDirectory(directory);

            if (File.Exists(destination))
            {
                progress?.Report(new OperationProgress("esd.verify", null, "Conferindo o arquivo já baixado..."));
                return await MatchesAsync(destination, image, cancellationToken).ConfigureAwait(false)
                    ? OperationResults.Ok(destination)
                    : Fail(OperationErrorCode.HashMismatch, $"'{destination}' já existe e não confere com o catálogo.");
            }

            var downloaded = File.Exists(partial) ? new FileInfo(partial).Length : 0;
            var root = Path.GetPathRoot(Path.GetFullPath(directory));
            // UNC não tem DriveInfo; nesse caso a falta de espaço aparece no próprio aria2c.
            if (root is [_, ':', ..] && new DriveInfo(root).AvailableFreeSpace < image.SizeBytes - downloaded)
                return Fail(OperationErrorCode.Unknown, "Espaço em disco insuficiente para a imagem do Windows.");

            var aria2 = await _tools.ResolveAsync(Aria2ToolName, cancellationToken).ConfigureAwait(false);
            if (!aria2.IsSuccess || aria2.Value is null)
                return Fail(aria2.ErrorCode, aria2.Message ?? "aria2c indisponível.");

            progress?.Report(new OperationProgress("esd.download", 0, "Baixando a imagem do Windows...", null, image.SizeBytes));
            var run = await _runner.RunAsync(
                new ProcessRunOptions(
                    aria2.Value.ExecutablePath,
                    [
                        $"--dir={directory}",
                        $"--out={Path.GetFileName(partial)}",
                        "--continue=true",
                        "--auto-file-renaming=false",
                        "--file-allocation=none",
                        "--split=8",
                        "--max-connection-per-server=8",
                        "--min-split-size=1M",
                        "--max-tries=5",
                        "--retry-wait=2",
                        "--console-log-level=warn",
                        "--summary-interval=1",
                        image.Source.AbsoluteUri,
                    ],
                    Timeout: DownloadTimeout,
                    OnStandardOutput: line => Report(line, image.SizeBytes, progress),
                    CloseStandardInput: true),
                cancellationToken).ConfigureAwait(false);

            // O parcial e o controle do aria2c ficam para a próxima tentativa continuar de onde parou.
            if (run.TimedOut)
                return Fail(OperationErrorCode.Timeout, "O download excedeu o tempo limite.");
            if (run.ExitCode != 0 || !File.Exists(partial))
                return Fail(OperationErrorCode.ProcessNonZeroExit, $"aria2c terminou com código {run.ExitCode}.", run.ExitCode);

            progress?.Report(new OperationProgress("esd.verify", null, "Conferindo a integridade..."));
            if (!await MatchesAsync(partial, image, cancellationToken).ConfigureAwait(false))
            {
                File.Delete(partial);
                return Fail(OperationErrorCode.HashMismatch, "A imagem baixada não confere com o catálogo e foi removida.");
            }

            File.Move(partial, destination);
            progress?.Report(new OperationProgress("esd.done", 100, "Imagem do Windows pronta."));
            return OperationResults.Ok(destination);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Fail(OperationErrorCode.Unknown, $"Falha de E/S ao baixar a imagem: {ex.Message}");
        }
    }

    private static async Task<bool> MatchesAsync(string path, WindowsImage image, CancellationToken cancellationToken)
    {
        if (new FileInfo(path).Length != image.SizeBytes)
            return false;

        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan);
#pragma warning disable CA5350 // O catálogo da 24H2 só publica SHA-1.
        var hash = image.Hash.Length == 64
            ? await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false)
            : await SHA1.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
#pragma warning restore CA5350
        return Convert.ToHexString(hash).Equals(image.Hash, StringComparison.OrdinalIgnoreCase);
    }

    private static void Report(string line, long total, IProgress<OperationProgress>? progress)
    {
        if (progress is not null && Percentage().Match(line) is { Success: true } match)
        {
            var percent = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            progress.Report(new OperationProgress("esd.download", percent, null, total * percent / 100, total));
        }
    }

    [GeneratedRegex(@"\((\d{1,3})%\)")]
    private static partial Regex Percentage();

    private static OperationResult<string> Fail(OperationErrorCode code, string message, int? exitCode = null) =>
        OperationResults.Fail<string>(code, message, exitCode);
}
