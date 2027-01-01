using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Diagnostics;
using WinProvision.Core.Process;

namespace WinProvision.Extensions.WinPe;

/// <summary>
/// Lê os catálogos oficiais de ESD definidos em <c>windows-releases.json</c> (arquivos <c>products.cab</c> ou <c>products.xml</c>
/// publicados pela Microsoft).
/// </summary>
public sealed class WindowsImageCatalog : IWindowsImageCatalog
{
    private const long MaxCatalogBytes = 8 * 1024 * 1024;

    private readonly IProcessRunner _runner;
    private readonly HttpClient _http;

    public WindowsImageCatalog(IProcessRunner runner, HttpClient http)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _http = http ?? throw new ArgumentNullException(nameof(http));
    }

    public async Task<OperationResult<IReadOnlyList<WindowsImage>>> GetImagesAsync(
        WindowsReleaseInfo release,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(release);
        if (!Uri.TryCreate(release.CatalogUrl, UriKind.Absolute, out var uri) || !WindowsReleaseCatalog.IsTrustedCatalogUrl(uri))
            return Fail(OperationErrorCode.InvalidArgument, $"URL de catálogo não confiável para '{release.Id}': '{release.CatalogUrl}'.");

        var isCab = release.CatalogFormat == WindowsCatalogFormat.Cab;
        var work = Directory.CreateTempSubdirectory("winpe-catalog-").FullName;
        try
        {
            var download = Path.Combine(work, isCab ? "products.cab" : "products.xml");
            using (var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode)
                    return Fail(OperationErrorCode.NetworkUnavailable, $"HTTP {(int)response.StatusCode} ao baixar o catálogo do Windows.");
                if (response.Content.Headers.ContentLength > MaxCatalogBytes)
                    return Fail(OperationErrorCode.CatalogError, "O catálogo do Windows é maior que o esperado.");

                await response.Content.LoadIntoBufferAsync(MaxCatalogBytes, cancellationToken).ConfigureAwait(false);
                await using var target = File.Create(download);
                await response.Content.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
            }

            var xml = Path.Combine(work, "products.xml");
            if (isCab)
            {
                // Extrair para subpasta evita "Não é possível expandir um arquivo em si mesmo" no expand.exe pt-BR.
                var extractDir = Path.Combine(work, "extracted");
                Directory.CreateDirectory(extractDir);
                xml = Path.Combine(extractDir, "products.xml");

                // O WinPE 26100 não inclui tar.exe; a extração do products.cab usa expand.exe.
                var run = await _runner.RunAsync(
                    new ProcessRunOptions(
                        Path.Combine(Environment.SystemDirectory, "expand.exe"),
                        ["-R", "-F:products.xml", download, extractDir],
                        Timeout: TimeSpan.FromMinutes(2),
                        CloseStandardInput: true),
                    cancellationToken).ConfigureAwait(false);

                if (run.TimedOut || run.ExitCode != 0 || !File.Exists(xml))
                    return Fail(OperationErrorCode.CatalogError, "Não foi possível extrair o catálogo do Windows.");
            }

            await using var stream = File.OpenRead(xml);
            return Parse(stream);
        }
        catch (HttpRequestException ex)
        {
            return Fail(OperationErrorCode.NetworkUnavailable, $"Falha de rede: {LogSanitizer.Sanitize(ex.Message)}");
        }
        catch (XmlException ex)
        {
            return Fail(OperationErrorCode.CatalogError, $"Catálogo do Windows inválido: {ex.Message}");
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public static OperationResult<IReadOnlyList<WindowsImage>> Parse(Stream xml)
    {
        using var reader = XmlReader.Create(xml, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });

        var entries = new List<(WindowsImage Image, string Edition)>();
        foreach (var file in XDocument.Load(reader).Descendants("File"))
        {
            string Read(string name) => file.Element(name)?.Value.Trim() ?? string.Empty;

            var name = Read("FileName");
            var hash = Read("Sha256");
            if (hash.Length == 0)
                hash = Read("Sha1");
            if (!WindowsImageSource.IsSafeFileName(name)
                || !WindowsImageSource.IsHash(hash)
                || !long.TryParse(Read("Size"), NumberStyles.None, CultureInfo.InvariantCulture, out var size)
                || !Uri.TryCreate(Read("FilePath"), UriKind.Absolute, out var source)
                || !WindowsImageSource.IsTrusted(source))
                continue;

            entries.Add((new WindowsImage(name, Read("LanguageCode"), Read("Architecture"), [], size, hash.ToLowerInvariant(), source), Read("Edition")));
        }

        if (entries.Count == 0)
            return Fail(OperationErrorCode.CatalogError, "O catálogo do Windows não trouxe nenhuma imagem utilizável.");

        IReadOnlyList<WindowsImage> images =
        [
            .. entries
                .GroupBy(e => e.Image.Source)
                .Select(g => g.First().Image with { Editions = [.. g.Select(e => e.Edition).Distinct(StringComparer.OrdinalIgnoreCase)] })
        ];
        return OperationResults.Ok(images);
    }

    /// <summary>
    /// Normaliza nomes comuns ou localizados para o <c>EditionId</c> canônico do catálogo da Microsoft
    /// (ex.: <c>Core</c>, <c>CoreSingleLanguage</c>, <c>Professional</c>, <c>Education</c>, <c>Enterprise</c>).
    /// </summary>
    public static string NormalizeEditionId(string? edition)
    {
        if (string.IsNullOrWhiteSpace(edition))
            return string.Empty;

        var trimmed = edition.Trim();
        return trimmed.ToUpperInvariant() switch
        {
            "HOME" or "WINDOWS 11 HOME" or "WINDOWS 10 HOME" or "CORE" => "Core",
            "HOME N" or "WINDOWS 11 HOME N" or "WINDOWS 10 HOME N" or "COREN" => "CoreN",
            "HOME SINGLE LANGUAGE" or "WINDOWS 11 HOME SINGLE LANGUAGE" or "WINDOWS 10 HOME SINGLE LANGUAGE" or "CORESINGLELANGUAGE" => "CoreSingleLanguage",
            "PRO" or "WINDOWS 11 PRO" or "WINDOWS 10 PRO" or "PROFESSIONAL" => "Professional",
            "PRO N" or "WINDOWS 11 PRO N" or "WINDOWS 10 PRO N" or "PROFESSIONALN" => "ProfessionalN",
            "PRO EDUCATION" or "WINDOWS 11 PRO EDUCATION" or "WINDOWS 10 PRO EDUCATION" or "PROFESSIONALEDUCATION" => "ProfessionalEducation",
            "PRO EDUCATION N" or "WINDOWS 11 PRO EDUCATION N" or "WINDOWS 10 PRO EDUCATION N" or "PROFESSIONALEDUCATIONN" => "ProfessionalEducationN",
            "PRO FOR WORKSTATIONS" or "WINDOWS 11 PRO FOR WORKSTATIONS" or "WINDOWS 10 PRO FOR WORKSTATIONS" or "PROFESSIONALWORKSTATION" => "ProfessionalWorkstation",
            "PRO N FOR WORKSTATIONS" or "WINDOWS 11 PRO N FOR WORKSTATIONS" or "WINDOWS 10 PRO N FOR WORKSTATIONS" or "PROFESSIONALWORKSTATIONN" => "ProfessionalWorkstationN",
            "EDUCATION" or "WINDOWS 11 EDUCATION" or "WINDOWS 10 EDUCATION" => "Education",
            "EDUCATION N" or "WINDOWS 11 EDUCATION N" or "WINDOWS 10 EDUCATION N" or "EDUCATIONN" => "EducationN",
            "ENTERPRISE" or "WINDOWS 11 ENTERPRISE" or "WINDOWS 10 ENTERPRISE" => "Enterprise",
            "ENTERPRISE N" or "WINDOWS 11 ENTERPRISE N" or "WINDOWS 10 ENTERPRISE N" or "ENTERPRISEN" => "EnterpriseN",
            _ => trimmed,
        };
    }

    /// <summary>
    /// Seleciona exatamente uma imagem do catálogo para o trio (<paramref name="languageCode"/>,
    /// <paramref name="architecture"/>, <paramref name="editionId"/>). Zero ou mais de uma aborta.
    /// </summary>
    public static OperationResult<WindowsImage> SelectImage(
        IReadOnlyList<WindowsImage> images,
        string languageCode,
        string architecture,
        string editionId)
    {
        ArgumentNullException.ThrowIfNull(images);

        if (string.IsNullOrWhiteSpace(languageCode))
            return OperationResults.Fail<WindowsImage>(OperationErrorCode.InvalidArgument, "Informe o código de idioma da imagem.");
        if (string.IsNullOrWhiteSpace(architecture))
            return OperationResults.Fail<WindowsImage>(OperationErrorCode.InvalidArgument, "Informe a arquitetura da imagem.");

        var normalizedEdition = NormalizeEditionId(editionId);
        if (string.IsNullOrEmpty(normalizedEdition))
            return OperationResults.Fail<WindowsImage>(OperationErrorCode.InvalidArgument, "Informe o EditionId da imagem.");

        var matches = images
            .Where(img =>
                string.Equals(img.LanguageCode, languageCode.Trim(), StringComparison.OrdinalIgnoreCase)
                && string.Equals(img.Architecture, architecture.Trim(), StringComparison.OrdinalIgnoreCase)
                && img.Editions.Any(ed => string.Equals(NormalizeEditionId(ed), normalizedEdition, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (matches.Count == 0)
        {
            return OperationResults.Fail<WindowsImage>(
                OperationErrorCode.PackageNotFound,
                $"Nenhuma imagem encontrada no catálogo para idioma='{languageCode}', arquitetura='{architecture}', edição='{normalizedEdition}'.");
        }

        if (matches.Count > 1)
        {
            var names = string.Join(", ", matches.Select(m => m.FileName));
            return OperationResults.Fail<WindowsImage>(
                OperationErrorCode.InvalidArgument,
                $"Mais de uma imagem encontrada no catálogo para '{languageCode}/{architecture}/{normalizedEdition}': {names}.");
        }

        return OperationResults.Ok(matches[0]);
    }

    private static OperationResult<IReadOnlyList<WindowsImage>> Fail(OperationErrorCode code, string message) =>
        OperationResults.Fail<IReadOnlyList<WindowsImage>>(code, message);
}
