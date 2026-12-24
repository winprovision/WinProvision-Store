// Adaptado de UniGetUI.PackageEngine.Managers.Generic.InstallerFeeds.FeedLocation — Copyright (c) 2025 Martí Climent — MIT License.
// Origem: https://github.com/Devolutions/UniGetUI. Ver THIRD-PARTY-NOTICES.md (BLOCO-429).
namespace WinProvision.Providers.InstallerPackages.Interop;

public static class FeedLocation
{
    public const string IndexFileName = "index.json";
    private const int MaxScanDepth = 3;

    /// <summary>
    /// Endereço de feed a partir do que o usuário escreveu: URL https, URL de arquivo ou caminho absoluto.
    /// http é recusado porque é o índice que fixa os hashes.
    /// </summary>
    public static bool TryParse(string? text, out Uri location)
    {
        location = null!;
        text = text?.Trim();
        if (string.IsNullOrEmpty(text))
            return false;
        if (Path.IsPathRooted(text) && !text.Contains("://", StringComparison.Ordinal))
        {
            if (!Path.IsPathFullyQualified(text))
                return false;
            location = new Uri(Path.GetFullPath(text));
            return true;
        }
        if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? uri))
            return false;
        if (uri.IsFile || uri.Scheme == Uri.UriSchemeHttps)
        {
            location = uri;
            return true;
        }
        return false;
    }

    public static Uri IndexUrl(Uri location) =>
        location.AbsolutePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
            ? location
            : new Uri(location.AbsoluteUri.TrimEnd('/') + "/" + IndexFileName);

    // Os caminhos do índice são relativos e não saem do feed: um índice não aponta instalações para outro servidor.
    public static Uri? ResolveWithin(Uri indexUrl, string? relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || relative.Contains('\\') || relative.StartsWith('/')
            || relative.Contains("://", StringComparison.Ordinal)
            || relative.Split('/').Any(segment => segment is ".." or "." or ""))
            return null;
        var resolved = new Uri(indexUrl, string.Join('/', relative.Split('/').Select(Uri.EscapeDataString)));
        string root = indexUrl.AbsoluteUri[..(indexUrl.AbsoluteUri.LastIndexOf('/') + 1)];
        return resolved.AbsoluteUri.StartsWith(root, StringComparison.Ordinal) ? resolved : null;
    }

    public static IEnumerable<string> EnumerateFiles(string directory, IReadOnlyCollection<string> extensions)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            MaxRecursionDepth = MaxScanDepth,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
        };
        return Directory.EnumerateFiles(directory, "*", options)
            .Where(f => HasExtension(f, extensions))
            .Order(StringComparer.Ordinal);
    }

    public static bool HasExtension(string path, IReadOnlyCollection<string> extensions) =>
        extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public static string RelativeUrlPath(string folder, string file) =>
        Path.GetRelativePath(folder, file).Replace(Path.DirectorySeparatorChar, '/');
}
