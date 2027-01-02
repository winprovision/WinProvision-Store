using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Provisioning;
using WinProvision.Contracts.WinPe;

namespace WinProvision.Extensions.WinPe;

/// <summary>
/// Lê, valida e resolve a lista de versões do Windows (<c>data/windows-releases.json</c>).
/// Aceita somente catálogos HTTPS em domínios oficiais da Microsoft.
/// </summary>
public static partial class WindowsReleaseCatalog
{
    public const string EmbeddedResourceName = "WinProvision.Extensions.WinPe.windows-releases.json";
    public const int MaxCatalogBytes = 256 * 1024;

    private static readonly string[] TrustedHosts = ["download.microsoft.com", "go.microsoft.com"];

    private static readonly Lazy<WindowsReleaseCatalogDocument> EmbeddedDocument = new(LoadEmbeddedCore);
    private static readonly Lazy<string> EmbeddedJson = new(ReadEmbeddedJson);

    [GeneratedRegex("^[a-z0-9-]+$")]
    private static partial Regex IdPattern();

    public static bool IsTrustedCatalogUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && IsTrustedCatalogUrl(uri);

    public static bool IsTrustedCatalogUrl(Uri? uri) =>
        uri is not null
        && uri.IsAbsoluteUri
        && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
        && string.IsNullOrEmpty(uri.UserInfo)
        && TrustedHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase);

    public static WindowsReleaseCatalogDocument LoadEmbedded() => EmbeddedDocument.Value;

    public static string GetEmbeddedJson() => EmbeddedJson.Value;

    public static OperationResult<WindowsReleaseCatalogDocument> TryParseAndValidate(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return Invalid("O arquivo windows-releases.json está vazio.");

        if (Encoding.UTF8.GetByteCount(json) > MaxCatalogBytes)
            return Invalid("O arquivo windows-releases.json excede o tamanho máximo permitido (256 KB).");

        WindowsReleaseCatalogDocument? document;
        try
        {
            document = JsonSerializer.Deserialize(
                json.TrimStart('\uFEFF'),
                WinPeConfigJsonContext.Default.WindowsReleaseCatalogDocument);
        }
        catch (JsonException ex)
        {
            return Invalid($"JSON inválido em windows-releases.json ({ex.Path}, linha {ex.LineNumber + 1}).");
        }

        if (document is null)
            return Invalid("O arquivo windows-releases.json não pôde ser lido.");

        var validation = Validate(document);
        return validation.IsSuccess
            ? OperationResults.Ok(document)
            : OperationResults.Fail<WindowsReleaseCatalogDocument>(validation.ErrorCode, validation.Message!);
    }

    public static OperationResult Validate(WindowsReleaseCatalogDocument? document)
    {
        if (document is null)
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "Catálogo de versões ausente.");

        if (document.SchemaVersion != WindowsReleaseCatalogDocument.CurrentSchemaVersion)
        {
            return OperationResult.Fail(
                OperationErrorCode.InvalidArgument,
                $"Versão de esquema de windows-releases.json não suportada: {document.SchemaVersion}. Esperada: {WindowsReleaseCatalogDocument.CurrentSchemaVersion}.");
        }

        if (document.Releases is null || document.Releases.Count == 0)
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "O catálogo de versões não contém nenhuma versão.");

        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var defaultCountByFamily = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var release in document.Releases)
        {
            if (release is null)
                return OperationResult.Fail(OperationErrorCode.InvalidArgument, "Entrada nula em windows-releases.json.");

            if (string.IsNullOrWhiteSpace(release.Id) || !IdPattern().IsMatch(release.Id))
                return OperationResult.Fail(OperationErrorCode.InvalidArgument, $"ID de versão inválido em windows-releases.json: '{release.Id}'.");

            if (!seenIds.Add(release.Id))
                return OperationResult.Fail(OperationErrorCode.InvalidArgument, $"ID de versão duplicado em windows-releases.json: '{release.Id}'.");

            if (release.OsFamily is not WindowsReleaseCatalogDocument.Windows11Family and not WindowsReleaseCatalogDocument.Windows10Family)
                return OperationResult.Fail(OperationErrorCode.InvalidArgument, $"Família de sistema inválida em '{release.Id}': '{release.OsFamily}'.");

            if (string.IsNullOrWhiteSpace(release.Version))
                return OperationResult.Fail(OperationErrorCode.InvalidArgument, $"Campo 'version' vazio em '{release.Id}'.");

            if (string.IsNullOrWhiteSpace(release.DisplayName))
                return OperationResult.Fail(OperationErrorCode.InvalidArgument, $"Campo 'displayName' vazio em '{release.Id}'.");

            if (!Enum.IsDefined(release.CatalogFormat))
                return OperationResult.Fail(OperationErrorCode.InvalidArgument, $"Formato de catálogo inválido em '{release.Id}'.");

            if (!IsTrustedCatalogUrl(release.CatalogUrl))
            {
                return OperationResult.Fail(
                    OperationErrorCode.InvalidArgument,
                    $"URL de catálogo não confiável em '{release.Id}': '{release.CatalogUrl}'. Use HTTPS em download.microsoft.com ou go.microsoft.com.");
            }

            defaultCountByFamily.TryGetValue(release.OsFamily, out var count);
            if (release.IsDefault)
                count++;
            defaultCountByFamily[release.OsFamily] = count;
        }

        foreach (var (family, count) in defaultCountByFamily)
        {
            if (count != 1)
            {
                return OperationResult.Fail(
                    OperationErrorCode.InvalidArgument,
                    $"A família '{family}' deve ter exatamente uma versão padrão (isDefault=true); encontradas: {count}.");
            }
        }

        return OperationResult.Ok();
    }

    public static string Serialize(WindowsReleaseCatalogDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return JsonSerializer.Serialize(document, WinPeConfigJsonContext.Default.WindowsReleaseCatalogDocument);
    }

    /// <summary>Carrega o snapshot gravado na mídia WinPE; se ausente ou inválido, usa a cópia embutida.</summary>
    public static WindowsReleaseCatalogDocument LoadFromMediaOrEmbedded(string? mediaRoot)
    {
        if (!string.IsNullOrWhiteSpace(mediaRoot))
        {
            var path = Path.Combine(mediaRoot, ProvisioningMediaLayout.WinPeWindowsReleasesRelativePath);
            try
            {
                if (File.Exists(path) && new FileInfo(path).Length <= MaxCatalogBytes)
                {
                    var json = File.ReadAllText(path, Encoding.UTF8);
                    var parsed = TryParseAndValidate(json);
                    if (parsed.IsSuccess && parsed.Value is not null)
                        return parsed.Value;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return LoadEmbedded();
    }

    public static WindowsReleaseInfo? FindById(WindowsReleaseCatalogDocument document, string? releaseId) =>
        string.IsNullOrWhiteSpace(releaseId)
            ? null
            : document.Releases.FirstOrDefault(r => string.Equals(r.Id, releaseId.Trim(), StringComparison.OrdinalIgnoreCase));

    public static IReadOnlyList<WindowsReleaseInfo> GetByFamily(WindowsReleaseCatalogDocument document, string osFamily) =>
        [.. document.Releases.Where(r => string.Equals(r.OsFamily, osFamily, StringComparison.OrdinalIgnoreCase))];

    public static WindowsReleaseInfo? GetDefault(WindowsReleaseCatalogDocument document, string osFamily)
    {
        var family = GetByFamily(document, osFamily);
        return family.FirstOrDefault(r => r.IsDefault) ?? family.FirstOrDefault();
    }

    private static WindowsReleaseCatalogDocument LoadEmbeddedCore()
    {
        var parsed = TryParseAndValidate(ReadEmbeddedJson());
        if (!parsed.IsSuccess || parsed.Value is null)
            throw new InvalidOperationException($"Recurso embutido windows-releases.json inválido: {parsed.Message}");
        return parsed.Value;
    }

    private static string ReadEmbeddedJson()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedResourceName)
            ?? throw new InvalidOperationException($"Recurso embutido '{EmbeddedResourceName}' não encontrado.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static OperationResult<WindowsReleaseCatalogDocument> Invalid(string message) =>
        OperationResults.Fail<WindowsReleaseCatalogDocument>(OperationErrorCode.InvalidArgument, message);
}
