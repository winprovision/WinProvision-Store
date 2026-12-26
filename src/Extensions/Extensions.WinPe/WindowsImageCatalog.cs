using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Process;

namespace WinProvision.Extensions.WinPe;

/// <summary>
/// Lê os catálogos oficiais de ESD: o <c>products.cab</c> da Media Creation Tool (24H2) e os <c>products.xml</c>
/// publicados no Microsoft Download Center (25H2: id 108396; 26H2: id 108844).
/// </summary>
public sealed class WindowsImageCatalog : IWindowsImageCatalog
{
    public static Uri CatalogUri(WindowsRelease release) => release switch
    {
        WindowsRelease.Windows11Version24H2 => new("https://go.microsoft.com/fwlink/?LinkId=2156292"),
        WindowsRelease.Windows11Version25H2 => new("https://download.microsoft.com/download/eb1cc454-1c9a-4c94-adf8-b30c7f3d03d1/products.xml"),
        WindowsRelease.Windows11Version26H2 => new("https://download.microsoft.com/download/94d0e279-394d-40cf-a23a-3f466694fe27/products.xml"),
        _ => throw new ArgumentOutOfRangeException(nameof(release)),
    };

    private const long MaxCatalogBytes = 8 * 1024 * 1024;

    private readonly IProcessRunner _runner;
    private readonly HttpClient _http;

    public WindowsImageCatalog(IProcessRunner runner, HttpClient http)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _http = http ?? throw new ArgumentNullException(nameof(http));
    }

    public async Task<OperationResult<IReadOnlyList<WindowsImage>>> GetImagesAsync(
        WindowsRelease release,
        CancellationToken cancellationToken = default)
    {
        var uri = CatalogUri(release);
        var isCab = release == WindowsRelease.Windows11Version24H2;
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
                var run = await _runner.RunAsync(
                    new ProcessRunOptions(
                        Path.Combine(Environment.SystemDirectory, "tar.exe"),
                        ["-xf", download, "-C", work, "products.xml"],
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
            return Fail(OperationErrorCode.NetworkUnavailable, $"Falha de rede: {ex.Message}");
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

    private static OperationResult<IReadOnlyList<WindowsImage>> Fail(OperationErrorCode code, string message) =>
        OperationResults.Fail<IReadOnlyList<WindowsImage>>(code, message);
}
