using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Process;
using WinProvision.Core.Tools;
using WinProvision.Extensions.WinPe.Network;

namespace WinProvision.Extensions.WinPe;

/// <summary>
/// Baixa o ESD com o <c>aria2c</c> verificado (com fallback opcional para <see cref="HttpClient"/> com <c>Range</c>)
/// e confere o hash do catálogo. Em hash divergente, remove o parcial e faz uma nova tentativa do zero.
/// </summary>
/// <remarks>
/// Não usa o <c>IDownloadService</c>, que exige HTTPS e SHA-256: a Microsoft entrega o ESD por HTTP e, na 24H2, só publica SHA-1.
/// </remarks>
public sealed partial class WindowsImageDownloader : IWindowsImageDownloader
{
    private const string Aria2ToolName = "aria2";
    private const int MaxHashAttempts = 2;
    private const int HttpBufferSize = 1 << 20;
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromHours(12);

    private readonly IToolLocator _tools;
    private readonly IProcessRunner _runner;
    private readonly HttpClient? _httpClient;
    private readonly WinPeProxyConfig? _proxy;
    private readonly string? _proxyConfigDirectory;

    public WindowsImageDownloader(IToolLocator tools, IProcessRunner runner)
        : this(tools, runner, httpClient: null, proxy: null, proxyConfigDirectory: null)
    {
    }

    public WindowsImageDownloader(
        IToolLocator tools,
        IProcessRunner runner,
        HttpClient? httpClient,
        WinPeProxyConfig? proxy = null,
        string? proxyConfigDirectory = null)
    {
        _tools = tools ?? throw new ArgumentNullException(nameof(tools));
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _httpClient = httpClient;
        _proxy = proxy;
        _proxyConfigDirectory = proxyConfigDirectory;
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

        var proxyConfigResult = WinPeProxyConfigurator.BuildAria2ConfigFileContent(_proxy);
        if (!proxyConfigResult.IsSuccess)
            return Fail(proxyConfigResult.ErrorCode, proxyConfigResult.Message!);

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
            var remaining = Math.Max(0, image.SizeBytes - downloaded);
            var root = Path.GetPathRoot(Path.GetFullPath(directory));
            // UNC não tem DriveInfo; nesse caso a falta de espaço aparece no próprio download.
            if (root is [_, ':', ..] && new DriveInfo(root).AvailableFreeSpace < remaining)
                return Fail(OperationErrorCode.Unknown, "Espaço em disco insuficiente para a imagem do Windows.");

            for (var attempt = 1; attempt <= MaxHashAttempts; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var transfer = await TryAria2Async(
                    image,
                    directory,
                    partial,
                    proxyConfigResult.Value,
                    progress,
                    cancellationToken).ConfigureAwait(false);

                if (!transfer.IsSuccess
                    && _httpClient is not null
                    && transfer.ErrorCode is not (OperationErrorCode.Cancelled or OperationErrorCode.Timeout))
                {
                    progress?.Report(new OperationProgress(
                        "esd.fallback",
                        null,
                        "aria2c indisponível ou falhou; retomando download via HTTP com Range..."));

                    transfer = await DownloadWithHttpRangeAsync(
                        image,
                        partial,
                        progress,
                        cancellationToken).ConfigureAwait(false);
                }

                if (!transfer.IsSuccess)
                    return transfer;

                progress?.Report(new OperationProgress("esd.verify", null, "Conferindo a integridade..."));
                if (await MatchesAsync(partial, image, cancellationToken).ConfigureAwait(false))
                {
                    DeleteIfExists(partial + ".aria2");
                    File.Move(partial, destination);
                    progress?.Report(new OperationProgress("esd.done", 100, "Imagem do Windows pronta."));
                    return OperationResults.Ok(destination);
                }

                DeletePartialFiles(partial);
                if (attempt < MaxHashAttempts)
                {
                    progress?.Report(new OperationProgress(
                        "esd.retry",
                        0,
                        "A imagem baixada não confere com o catálogo; tentando novamente do zero..."));
                }
            }

            return Fail(OperationErrorCode.HashMismatch, "A imagem baixada não confere com o catálogo e foi removida.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return OperationResults.Cancelled<string>("Download da imagem do Windows cancelado.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Fail(
                OperationErrorCode.Unknown,
                $"Falha de E/S ao baixar a imagem: {WinPeProxyConfigurator.SanitizeText(ex.Message, _proxy)}");
        }
    }

    private async Task<OperationResult<string>> TryAria2Async(
        WindowsImage image,
        string directory,
        string partial,
        string? aria2ProxyConfigContent,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var aria2 = await _tools.ResolveAsync(Aria2ToolName, cancellationToken).ConfigureAwait(false);
        if (!aria2.IsSuccess || aria2.Value is null)
            return Fail(aria2.ErrorCode, WinPeProxyConfigurator.SanitizeText(aria2.Message, _proxy) is { Length: > 0 } msg ? msg : "aria2c indisponível.");

        string? tempProxyConfigPath = null;
        try
        {
            var args = new List<string>
            {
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
            };

            IReadOnlyDictionary<string, string>? env = null;
            if (aria2ProxyConfigContent is not null)
            {
                var configDir = string.IsNullOrWhiteSpace(_proxyConfigDirectory)
                    ? Path.GetTempPath()
                    : _proxyConfigDirectory;
                Directory.CreateDirectory(configDir);
                tempProxyConfigPath = Path.Combine(configDir, $"winpe-aria2-proxy-{Guid.NewGuid():N}.conf");
                await File.WriteAllTextAsync(
                    tempProxyConfigPath,
                    aria2ProxyConfigContent,
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                    cancellationToken).ConfigureAwait(false);

                // Credenciais vão apenas no arquivo temporário, nunca na linha de comando nem em variáveis herdadas.
                args.Add($"--conf-path={tempProxyConfigPath}");
                env = WinPeProxyConfigurator.BuildAria2SanitizedEnvironment();
            }

            args.Add(image.Source.AbsoluteUri);

            progress?.Report(new OperationProgress("esd.download", 0, "Baixando a imagem do Windows...", null, image.SizeBytes));
            var run = await _runner.RunAsync(
                new ProcessRunOptions(
                    aria2.Value.ExecutablePath,
                    args,
                    Timeout: DownloadTimeout,
                    EnvironmentVariables: env,
                    OnStandardOutput: line => Report(line, image.SizeBytes, progress),
                    CloseStandardInput: true),
                cancellationToken).ConfigureAwait(false);

            // O parcial e o controle do aria2c ficam para a próxima tentativa continuar de onde parou.
            if (run.TimedOut)
                return Fail(OperationErrorCode.Timeout, "O download excedeu o tempo limite.");
            if (run.ExitCode != 0 || !File.Exists(partial))
                return Fail(OperationErrorCode.ProcessNonZeroExit, $"aria2c terminou com código {run.ExitCode}.", run.ExitCode);

            return OperationResults.Ok(partial);
        }
        finally
        {
            if (tempProxyConfigPath is not null)
                DeleteIfExists(tempProxyConfigPath);
        }
    }

    private async Task<OperationResult<string>> DownloadWithHttpRangeAsync(
        WindowsImage image,
        string partial,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var restartedAfter416 = false;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            long existingBytes = 0;
            if (File.Exists(partial))
            {
                existingBytes = new FileInfo(partial).Length;
                if (existingBytes > image.SizeBytes)
                {
                    DeletePartialFiles(partial);
                    existingBytes = 0;
                }
                else if (existingBytes == image.SizeBytes)
                {
                    return OperationResults.Ok(partial);
                }
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, image.Source);
            if (existingBytes > 0)
                request.Headers.Range = new RangeHeaderValue(existingBytes, null);

            try
            {
                using var response = await _httpClient!.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken).ConfigureAwait(false);

                if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && existingBytes > 0 && !restartedAfter416)
                {
                    restartedAfter416 = true;
                    DeletePartialFiles(partial);
                    continue;
                }

                if (response.StatusCode == HttpStatusCode.ProxyAuthenticationRequired)
                {
                    return Fail(
                        OperationErrorCode.NetworkUnavailable,
                        "O proxy recusou autenticação (HTTP 407) ao baixar a imagem do Windows.");
                }

                if (!response.IsSuccessStatusCode)
                {
                    return Fail(
                        OperationErrorCode.NetworkUnavailable,
                        $"HTTP {(int)response.StatusCode} ao baixar a imagem do Windows.");
                }

                var append = false;
                if (existingBytes > 0 && response.StatusCode == HttpStatusCode.PartialContent)
                {
                    var rangeFrom = response.Content.Headers.ContentRange?.From;
                    if (rangeFrom is not null && rangeFrom.Value != existingBytes)
                    {
                        return Fail(
                            OperationErrorCode.NetworkUnavailable,
                            $"O servidor retornou faixa inesperada (início {rangeFrom.Value}, esperado {existingBytes}).");
                    }

                    append = true;
                }
                else if (existingBytes > 0)
                {
                    // O servidor respondeu 200 OK ignorando Range: reinicia o arquivo do byte 0.
                    existingBytes = 0;
                }

                var mode = append ? FileMode.Append : FileMode.Create;
                var totalBytes = image.SizeBytes;
                var processed = existingBytes;

                await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
                await using (var target = new FileStream(
                    partial, mode, FileAccess.Write, FileShare.None, HttpBufferSize, FileOptions.Asynchronous))
                {
                    var buffer = new byte[HttpBufferSize];
                    while (true)
                    {
                        var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                        if (read == 0)
                            break;

                        await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                        processed += read;

                        if (progress is not null && totalBytes > 0)
                        {
                            var percent = Math.Clamp((int)(processed * 100 / totalBytes), 0, 100);
                            progress.Report(new OperationProgress("esd.download", percent, null, processed, totalBytes));
                        }
                    }
                }

                return OperationResults.Ok(partial);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return OperationResults.Cancelled<string>("Download da imagem do Windows cancelado.");
            }
            catch (HttpRequestException ex)
            {
                return Fail(
                    OperationErrorCode.NetworkUnavailable,
                    $"Falha HTTP ao baixar a imagem do Windows: {WinPeProxyConfigurator.SanitizeText(ex.Message, _proxy)}");
            }
        }
    }

    private static void DeletePartialFiles(string partial)
    {
        DeleteIfExists(partial);
        DeleteIfExists(partial + ".aria2");
    }

    private static void DeleteIfExists(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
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
