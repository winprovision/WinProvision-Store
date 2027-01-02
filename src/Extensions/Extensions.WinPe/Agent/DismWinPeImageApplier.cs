using System.Globalization;
using System.Text.RegularExpressions;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Process;
using WinProvision.Extensions.WinPe.Ffu;

namespace WinProvision.Extensions.WinPe.Agent;

/// <summary>Metadados de um índice dentro de um arquivo <c>.wim</c>, <c>.esd</c> ou <c>.swm</c>.</summary>
public sealed record WinPeImageIndexEntry(int Index, string Name, string? EditionId = null, IReadOnlyList<string>? Languages = null);

/// <summary>
/// Implementação real de <see cref="IWinPeImageApplier"/> usando <c>dism.exe</c>:
/// resolve o índice pela edição (<c>/Get-WimInfo</c>) sem menu interativo e aplica com
/// <c>/Apply-Image</c> (suportando <c>.swm</c> via <c>/SWMFile</c>, <c>/Compact</c> e <c>/ScratchDir</c>).
/// Sem <c>/CheckIntegrity</c>: a imagem baixada já tem o hash conferido no download e na cópia para a WP_STAGE.
/// </summary>
public sealed partial class DismWinPeImageApplier : IWinPeImageApplier
{
    private static readonly TimeSpan InspectTimeout = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan ApplyTimeout = TimeSpan.FromHours(2);

    private readonly IProcessRunner _processRunner;
    private readonly string _dismPath;

    public DismWinPeImageApplier(IProcessRunner processRunner, string? dismPath = null)
    {
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _dismPath = string.IsNullOrWhiteSpace(dismPath)
            ? Path.Combine(Environment.SystemDirectory, "dism.exe")
            : dismPath;
    }

    public async Task<OperationResult> ApplyAsync(
        WinPeImageApplyRequest request,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.ImagePath) || !Path.IsPathFullyQualified(request.ImagePath))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "Caminho da imagem inválido para DISM /Apply-Image.");

        if (string.IsNullOrWhiteSpace(request.ApplyDirectory) || !Path.IsPathFullyQualified(request.ApplyDirectory))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "Diretório de destino inválido para DISM /Apply-Image.");

        if (string.IsNullOrWhiteSpace(request.ScratchDirectory) || !Path.IsPathFullyQualified(request.ScratchDirectory))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "Diretório ScratchDir inválido para DISM /Apply-Image.");

        if (!IsSafeDismValue(request.ImagePath)
            || !IsSafeDismValue(request.ApplyDirectory)
            || !IsSafeDismValue(request.ScratchDirectory))
        {
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "Os caminhos informados para o DISM contêm caracteres não permitidos.");
        }

        // 1. Resolver o índice da imagem sem interação.
        var indexResult = await ResolveIndexAsync(request, cancellationToken).ConfigureAwait(false);
        if (!indexResult.IsSuccess)
            return OperationResult.Fail(indexResult.ErrorCode, indexResult.Message!, indexResult.NativeExitCode);

        var resolvedIndex = indexResult.Value;

        // 2. Montar argumentos do DISM /Apply-Image.
        var args = new List<string>
        {
            "/English",
            "/Apply-Image",
            $"/ImageFile:{request.ImagePath}",
        };

        var swmPattern = BuildSwmPattern(request.ImagePath, request.SplitPartPaths);
        if (swmPattern is not null)
        {
            if (!IsSafeDismValue(swmPattern))
                return OperationResult.Fail(OperationErrorCode.InvalidArgument, "Padrão /SWMFile inválido.");
            args.Add($"/SWMFile:{swmPattern}");
        }

        args.Add($"/Index:{resolvedIndex.ToString(CultureInfo.InvariantCulture)}");
        args.Add($"/ApplyDir:{request.ApplyDirectory}");
        if (request.CompactOs)
            args.Add("/Compact");
        args.Add($"/ScratchDir:{request.ScratchDirectory}");

        progress?.Report(new OperationProgress(
            "dism.apply",
            0,
            $"Aplicando imagem do Windows (índice {resolvedIndex}) em {request.ApplyDirectory}..."));

        double? lastReported = null;
        var run = await _processRunner.RunAsync(
            new ProcessRunOptions(
                FileName: _dismPath,
                Arguments: args,
                Timeout: ApplyTimeout,
                OnStandardOutput: line => ReportProgress(line, ref lastReported, progress),
                CloseStandardInput: true),
            cancellationToken).ConfigureAwait(false);

        if (run.TimedOut)
            return OperationResult.Fail(OperationErrorCode.Timeout, "DISM /Apply-Image excedeu o tempo limite.");

        if (run.ExitCode != 0)
        {
            var detail = WinPeToolOutput.Summarize(run);
            return OperationResult.Fail(
                OperationErrorCode.ProcessNonZeroExit,
                $"DISM /Apply-Image falhou com código {run.ExitCode}: {detail}",
                run.ExitCode);
        }

        progress?.Report(new OperationProgress("dism.apply", 100, "Imagem do Windows aplicada com sucesso."));
        return OperationResult.Ok($"Imagem aplicada (índice {resolvedIndex}).");
    }

    /// <summary>Resolve o índice da imagem a partir de <see cref="WinPeImageApplyRequest.EditionIndex"/> ou <see cref="WinPeImageApplyRequest.EditionId"/>.</summary>
    public async Task<OperationResult<int>> ResolveIndexAsync(
        WinPeImageApplyRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.EditionIndex is { } explicitIndex)
        {
            if (explicitIndex < 1)
                return OperationResults.Fail<int>(OperationErrorCode.InvalidArgument, "O índice da edição deve ser maior ou igual a 1.");

            var check = await _processRunner.RunAsync(
                new ProcessRunOptions(
                    FileName: _dismPath,
                    Arguments:
                    [
                        "/English",
                        "/Get-WimInfo",
                        $"/WimFile:{request.ImagePath}",
                        $"/Index:{explicitIndex.ToString(CultureInfo.InvariantCulture)}",
                    ],
                    Timeout: InspectTimeout,
                    CloseStandardInput: true),
                cancellationToken).ConfigureAwait(false);

            if (check.TimedOut)
                return OperationResults.Fail<int>(OperationErrorCode.Timeout, "DISM /Get-WimInfo excedeu o tempo limite.");

            if (check.ExitCode != 0)
            {
                return OperationResults.Fail<int>(
                    OperationErrorCode.PackageNotFound,
                    $"Índice {explicitIndex} não encontrado na imagem '{request.ImagePath}': {WinPeToolOutput.Summarize(check)}",
                    check.ExitCode);
            }

            return OperationResults.Ok(explicitIndex);
        }

        var normalizedEdition = WindowsImageCatalog.NormalizeEditionId(request.EditionId);
        if (string.IsNullOrEmpty(normalizedEdition))
        {
            return OperationResults.Fail<int>(
                OperationErrorCode.InvalidArgument,
                "Informe 'editionId' ou 'editionIndex' para selecionar a imagem sem interação.");
        }

        var listed = await ReadEntriesAsync(request.ImagePath, cancellationToken).ConfigureAwait(false);
        if (!listed.IsSuccess || listed.Value is null)
            return new OperationResult<int>(listed.Status, default, listed.ErrorCode, listed.Message, listed.NativeExitCode);

        var detailed = listed.Value;

        // 1. Preferência: casamento exato pelo EditionId oficial do DISM (ignora índices de Setup/WinPE sem EditionId).
        var installable = detailed.Where(e => !string.IsNullOrWhiteSpace(e.EditionId)).ToList();
        var editionMatches = installable
            .Where(e => string.Equals(WindowsImageCatalog.NormalizeEditionId(e.EditionId), normalizedEdition, StringComparison.OrdinalIgnoreCase))
            .ToList();

        // 2. Fallback: casamento pelo Name normalizado apenas quando a imagem não expõe 'Edition' em nenhum índice.
        var matches = editionMatches.Count > 0 || installable.Count > 0
            ? editionMatches
            : detailed
                .Where(e => string.Equals(WindowsImageCatalog.NormalizeEditionId(e.Name), normalizedEdition, StringComparison.OrdinalIgnoreCase))
                .ToList();

        if (matches.Count == 0)
        {
            var available = string.Join(", ", (installable.Count > 0 ? installable : detailed).Select(e => $"[{e.Index}] {e.EditionId ?? e.Name}"));
            return OperationResults.Fail<int>(
                OperationErrorCode.PackageNotFound,
                $"Edição '{normalizedEdition}' não encontrada em '{request.ImagePath}'. Índices disponíveis: {available}.");
        }

        if (matches.Count > 1)
        {
            var found = string.Join(", ", matches.Select(m => $"[{m.Index}] {m.Name}"));
            return OperationResults.Fail<int>(
                OperationErrorCode.InvalidArgument,
                $"Mais de um índice corresponde à edição '{normalizedEdition}' em '{request.ImagePath}': {found}. Informe 'editionIndex' explicitamente.");
        }

        return OperationResults.Ok(matches[0].Index);
    }

    /// <summary>Calcula o padrão <c>/SWMFile:&lt;dir&gt;\&lt;base&gt;*.swm</c> quando a imagem é dividida (.swm).</summary>
    public static string? BuildSwmPattern(string imagePath, IReadOnlyList<string>? splitPartPaths)
    {
        var isSwm = imagePath.EndsWith(".swm", StringComparison.OrdinalIgnoreCase)
            || (splitPartPaths is { Count: > 0 });
        if (!isSwm)
            return null;

        var dir = Path.GetDirectoryName(imagePath);
        var baseName = Path.GetFileNameWithoutExtension(imagePath);
        if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(baseName))
            return null;

        return Path.Combine(dir, baseName + "*.swm");
    }

    public async Task<OperationResult<IReadOnlyList<WinPeImageEdition>>> ListEditionsAsync(
        string imagePath,
        CancellationToken cancellationToken = default)
    {
        var listed = await ReadEntriesAsync(imagePath, cancellationToken).ConfigureAwait(false);
        if (!listed.IsSuccess || listed.Value is not { } entries)
            return new OperationResult<IReadOnlyList<WinPeImageEdition>>(listed.Status, default, listed.ErrorCode, listed.Message, listed.NativeExitCode);

        // ESDs oficiais da Microsoft incluem índices 1–3 de Setup Media / Windows PE / Windows Setup (sem EditionId).
        var withEditionId = entries.Where(e => !string.IsNullOrWhiteSpace(e.EditionId)).ToList();
        var effective = withEditionId.Count > 0 ? withEditionId : entries;
        return OperationResults.Ok<IReadOnlyList<WinPeImageEdition>>(
            [.. effective.Select(e => new WinPeImageEdition(e.Index, e.Name, e.EditionId, e.Languages))]);
    }

    private async Task<OperationResult<IReadOnlyList<WinPeImageIndexEntry>>> ReadEntriesAsync(
        string imagePath,
        CancellationToken cancellationToken)
    {
        var listRun = await _processRunner.RunAsync(
            new ProcessRunOptions(
                FileName: _dismPath,
                Arguments: ["/English", "/Get-WimInfo", $"/WimFile:{imagePath}"],
                Timeout: InspectTimeout,
                CloseStandardInput: true),
            cancellationToken).ConfigureAwait(false);

        if (listRun.TimedOut)
            return OperationResults.Fail<IReadOnlyList<WinPeImageIndexEntry>>(OperationErrorCode.Timeout, "DISM /Get-WimInfo excedeu o tempo limite.");

        if (listRun.ExitCode != 0)
        {
            return OperationResults.Fail<IReadOnlyList<WinPeImageIndexEntry>>(
                OperationErrorCode.ProcessNonZeroExit,
                $"DISM /Get-WimInfo falhou ao ler '{imagePath}' (código {listRun.ExitCode}): {WinPeToolOutput.Summarize(listRun)}",
                listRun.ExitCode);
        }

        var entries = ParseWimInfoSummary(listRun.StandardOutput);
        if (entries.Count == 0)
        {
            return OperationResults.Fail<IReadOnlyList<WinPeImageIndexEntry>>(
                OperationErrorCode.CatalogError,
                $"Nenhum índice de imagem foi retornado por DISM /Get-WimInfo para '{imagePath}'.");
        }

        // Consulta /Index:<n> para obter o campo oficial 'Edition : <EditionId>' (independente de idioma do Name).
        var detailed = new List<WinPeImageIndexEntry>(entries.Count);
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var detailRun = await _processRunner.RunAsync(
                new ProcessRunOptions(
                    FileName: _dismPath,
                    Arguments:
                    [
                        "/English",
                        "/Get-WimInfo",
                        $"/WimFile:{imagePath}",
                        $"/Index:{entry.Index.ToString(CultureInfo.InvariantCulture)}",
                    ],
                    Timeout: InspectTimeout,
                    CloseStandardInput: true),
                cancellationToken).ConfigureAwait(false);

            string? editionId = null;
            IReadOnlyList<string>? languages = null;
            if (!detailRun.TimedOut && detailRun.ExitCode == 0)
            {
                editionId = ParseDetailedEditionId(detailRun.StandardOutput);
                languages = ParseDetailedLanguages(detailRun.StandardOutput);
            }

            detailed.Add(entry with { EditionId = editionId, Languages = languages });
        }

        return OperationResults.Ok<IReadOnlyList<WinPeImageIndexEntry>>(detailed);
    }

    /// <summary>Analisa a saída de <c>dism /English /Get-WimInfo /WimFile:...</c>.</summary>
    public static IReadOnlyList<WinPeImageIndexEntry> ParseWimInfoSummary(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return [];

        var list = new List<WinPeImageIndexEntry>();
        int? currentIndex = null;

        foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            var idxMatch = IndexLinePattern().Match(line);
            if (idxMatch.Success && int.TryParse(idxMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedIdx))
            {
                currentIndex = parsedIdx;
                continue;
            }

            if (currentIndex.HasValue)
            {
                var nameMatch = NameLinePattern().Match(line);
                if (nameMatch.Success)
                {
                    list.Add(new WinPeImageIndexEntry(currentIndex.Value, nameMatch.Groups[1].Value.Trim()));
                    currentIndex = null;
                }
            }
        }

        return list;
    }

    /// <summary>Extrai o campo <c>Edition : &lt;id&gt;</c> da saída de <c>dism /English /Get-WimInfo /WimFile:... /Index:N</c>.</summary>
    public static string? ParseDetailedEditionId(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return null;

        foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var match = EditionLinePattern().Match(rawLine.Trim());
            if (match.Success)
            {
                var value = match.Groups[1].Value.Trim();
                if (!string.IsNullOrEmpty(value))
                    return value;
            }
        }

        return null;
    }

    /// <summary>Extrai os idiomas da seção <c>Languages :</c> de <c>dism /English /Get-WimInfo /Index:N</c>.</summary>
    public static IReadOnlyList<string> ParseDetailedLanguages(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return [];

        var langs = new List<string>();
        var inLanguages = false;
        foreach (var rawLine in output.Split(['\r', '\n']))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
                continue;

            if (!inLanguages)
            {
                if (LanguagesHeaderPattern().IsMatch(line))
                    inLanguages = true;
                continue;
            }

            if (line.Contains(':', StringComparison.Ordinal))
                break;

            var lang = DefaultSuffixPattern().Replace(line, string.Empty).Trim();
            if (lang.Length > 0 && !langs.Contains(lang, StringComparer.OrdinalIgnoreCase))
                langs.Add(lang);
        }

        return langs;
    }

    private static void ReportProgress(
        string line,
        ref double? lastReported,
        IProgress<OperationProgress>? progress)
    {
        if (progress is null || !WinPeFfuBackupService.TryParseDismProgress(line, out var pct))
            return;

        if (lastReported.HasValue && Math.Abs(lastReported.Value - pct) < 0.05)
            return;

        lastReported = pct;
        progress.Report(new OperationProgress("dism.apply", pct, line.Trim()));
    }

    private static bool IsSafeDismValue(string value) =>
        !string.IsNullOrWhiteSpace(value)
        && !value.Any(char.IsControl)
        && !value.Contains('"');

    [GeneratedRegex(@"^Index\s*:\s*(\d+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IndexLinePattern();

    [GeneratedRegex(@"^Name\s*:\s*(.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NameLinePattern();

    [GeneratedRegex(@"^Edition\s*:\s*(.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EditionLinePattern();

    [GeneratedRegex(@"^Languages\s*:\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LanguagesHeaderPattern();

    [GeneratedRegex(@"\s*\(Default\)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DefaultSuffixPattern();
}
