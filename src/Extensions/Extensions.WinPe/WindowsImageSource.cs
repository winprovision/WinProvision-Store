namespace WinProvision.Extensions.WinPe;

internal static class WindowsImageSource
{
    private const string Host = "dl.delivery.mp.microsoft.com";

    // O servidor de entrega só atende por HTTP; a integridade vem do hash do catálogo, obtido por HTTPS.
    public static bool IsTrusted(Uri source) =>
        source.IsAbsoluteUri
        && (source.Scheme == Uri.UriSchemeHttp || source.Scheme == Uri.UriSchemeHttps)
        && (source.Host.Equals(Host, StringComparison.OrdinalIgnoreCase)
            || source.Host.EndsWith("." + Host, StringComparison.OrdinalIgnoreCase));

    public static bool IsSafeFileName(string name) =>
        name.EndsWith(".esd", StringComparison.OrdinalIgnoreCase)
        && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    public static bool IsSha1(string hash) => hash.Length == 40 && hash.All(char.IsAsciiHexDigit);
}
