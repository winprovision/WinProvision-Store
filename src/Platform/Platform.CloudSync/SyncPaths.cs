namespace WinProvision.Platform.CloudSync;

/// <summary>Árvore aceita no repositório. Qualquer outro caminho (inclusive com <c>..</c>) é recusado.</summary>
public static class SyncPaths
{
    public const string Manifest = "manifest.json";
    public const string Profiles = "profiles";
    public const string Wallpapers = "wallpapers";
    public const string Collections = "collections";
    public const string OfficeConfiguration = "office/configuration.xml";

    private static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".webp", ".heic"];

    public static string Profile(string id) => Checked($"{Profiles}/{id}.json");

    public static string Collection(string id) => Checked($"{Collections}/{id}.json");

    public static string Wallpaper(string sha256, string extension) =>
        Checked($"{Wallpapers}/{sha256.ToLowerInvariant()}{extension.ToLowerInvariant()}");

    /// <summary>Caminho relativo do repositório, já normalizado (barras <c>/</c>).</summary>
    public static bool IsValid(string? path)
    {
        if (path == OfficeConfiguration)
            return true;

        var parts = path?.Split('/');
        if (parts is not [var folder, var file] || !IsSafeName(file))
            return false;

        var extension = Path.GetExtension(file);
        var stem = Path.GetFileNameWithoutExtension(file);
        return folder switch
        {
            Profiles or Collections => extension == ".json" && stem.Length > 0,
            Wallpapers => stem.Length == 64 && stem.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f')
                && ImageExtensions.Contains(extension, StringComparer.Ordinal),
            _ => false,
        };
    }

    private static bool IsSafeName(string name) =>
        name.Length is > 0 and <= 128 && name[0] != '.' && name[^1] is not ('.' or ' ')
        && !name.Contains("..", StringComparison.Ordinal)
        && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private static string Checked(string path) =>
        IsValid(path) ? path : throw new ArgumentException($"caminho de sincronização inválido: {path}");
}
