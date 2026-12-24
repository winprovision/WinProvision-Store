using System.Diagnostics.CodeAnalysis;
using System.Net;

namespace WinProvision.Providers.WinProvisionCatalog.Catalog;

/// <summary>
/// Validação estrita de caminhos relativos e URLs do catálogo v3.
/// Bloqueia travessia (<c>..</c>, <c>.</c>), barras invertidas, caminhos absolutos e URLs fora de HTTPS.
/// </summary>
public static class CatalogPathValidator
{
    public const int MaxRelativePathLength = 512;

    public static bool IsSafeRelativePath([NotNullWhen(true)] string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > MaxRelativePathLength)
            return false;

        if (!string.Equals(path, path.Trim(), StringComparison.Ordinal))
            return false;

        if (path[0] == '/' || path[^1] == '/')
            return false;

        foreach (var ch in path)
        {
            if (char.IsControl(ch) || ch is '\\' or ':' or '?' or '#' or '%' or '*' or '"' or '<' or '>' or '|')
                return false;
        }

        var segments = path.Split('/');
        foreach (var segment in segments)
        {
            if (segment.Length == 0 || segment is "." or "..")
                return false;
        }

        return true;
    }

    public static bool TryCombineRelativePath(
        string productPath,
        string detailPath,
        [NotNullWhen(true)] out string? combinedPath)
    {
        combinedPath = null;
        if (!IsSafeRelativePath(productPath) || !IsSafeRelativePath(detailPath))
            return false;

        var lastSlash = productPath.LastIndexOf('/');
        var candidate = lastSlash > 0
            ? string.Concat(productPath.AsSpan(0, lastSlash), "/", detailPath)
            : detailPath;

        if (!IsSafeRelativePath(candidate))
            return false;

        combinedPath = candidate;
        return true;
    }

    public static bool IsSha256Hex([NotNullWhen(true)] string? value)
    {
        if (value is not { Length: 64 })
            return false;

        foreach (var ch in value)
        {
            var isLowerHex = ch is (>= '0' and <= '9') or (>= 'a' and <= 'f');
            if (!isLowerHex)
                return false;
        }

        return true;
    }

    public static bool TryParseAllowedUrl(
        string? rawUrl,
        bool allowLoopbackHttp,
        [NotNullWhen(true)] out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(rawUrl))
            return false;

        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var parsed))
            return false;

        if (!IsAllowedUrl(parsed, allowLoopbackHttp))
            return false;

        uri = parsed;
        return true;
    }

    public static bool IsAllowedUrl([NotNullWhen(true)] Uri? uri, bool allowLoopbackHttp)
    {
        if (uri is null || !uri.IsAbsoluteUri)
            return false;

        if (!string.IsNullOrEmpty(uri.UserInfo) || string.IsNullOrWhiteSpace(uri.Host))
            return false;

        if (string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return true;

#if DEBUG
        if (allowLoopbackHttp &&
            string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            IsLoopbackHost(uri))
        {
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
}
