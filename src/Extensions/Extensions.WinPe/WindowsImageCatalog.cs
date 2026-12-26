using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Process;

namespace WinProvision.Extensions.WinPe;

/// <summary>Lê o catálogo da Media Creation Tool (<c>products.cab</c> com <c>products.xml</c>).</summary>
public sealed class WindowsImageCatalog : IWindowsImageCatalog
{
    /// <summary>Link oficial do catálogo do Windows 11 usado pela Media Creation Tool.</summary>
    public static readonly Uri CatalogUri = new("https://go.microsoft.com/fwlink/?LinkId=2156292");

    private const long MaxCabBytes = 8 * 1024 * 1024;

    private readonly IProcessRunner _runner;
    private readonly HttpClient _http;

    public WindowsImageCatalog(IProcessRunner runner, HttpClient http)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _http = http ?? throw new ArgumentNullException(nameof(http));
    }

    public async Task<OperationResult<IReadOnlyList<WindowsImage>>> GetImagesAsync(CancellationToken cancellationToken = default)
    {
        var work = Directory.CreateTempSubdirectory("winpe-catalog-").FullName;
        try
        {
            var cab = Path.Combine(work, "products.cab");
            using (var response = await _http.GetAsync(CatalogUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode)
                    return Fail(OperationErrorCode.NetworkUnavailable, $"HTTP {(int)response.StatusCode} ao baixar o catálogo do Windows.");
                if (response.Content.Headers.ContentLength > MaxCabBytes)
                    return Fail(OperationErrorCode.CatalogError, "O catálogo do Windows é maior que o esperado.");

                await response.Content.LoadIntoBufferAsync(MaxCabBytes, cancellationToken).ConfigureAwait(false);
                await using var target = File.Create(cab);
                await response.Content.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
            }

            var run = await _runner.RunAsync(
                new ProcessRunOptions(
                    Path.Combine(Environment.SystemDirectory, "tar.exe"),
                    ["-xf", cab, "-C", work, "products.xml"],
                    Timeout: TimeSpan.FromMinutes(2),
                    CloseStandardInput: true),
                cancellationToken).ConfigureAwait(false);

            var xml = Path.Combine(work, "products.xml");
            if (run.TimedOut || run.ExitCode != 0 || !File.Exists(xml))
                return Fail(OperationErrorCode.CatalogError, "Não foi possível extrair o catálogo do Windows.");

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
            var sha1 = Read("Sha1");
            if (!WindowsImageSource.IsSafeFileName(name)
                || !WindowsImageSource.IsSha1(sha1)
                || !long.TryParse(Read("Size"), NumberStyles.None, CultureInfo.InvariantCulture, out var size)
                || !Uri.TryCreate(Read("FilePath"), UriKind.Absolute, out var source)
                || !WindowsImageSource.IsTrusted(source))
                continue;

            entries.Add((new WindowsImage(name, Read("LanguageCode"), Read("Architecture"), [], size, sha1.ToLowerInvariant(), source), Read("Edition")));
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
