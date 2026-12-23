namespace WinProvision.Platform.Leftovers;

/// <summary>Onde uma pasta pode ser considerada sobra. Puro.</summary>
public static class LeftoverRules
{
    private static readonly string[] SharedNames =
        ["Microsoft", "Windows", "WindowsApps", "Common Files", "Packages", "Programs", "Temp", "WinProvision", "Package Cache"];

    /// <summary>
    /// Verdadeiro só para uma pasta abaixo de uma das raízes, fora das pastas compartilhadas e sem outro programa
    /// instalado dentro dela ou acima dela.
    /// </summary>
    public static bool IsOwnFolder(string? path, IReadOnlyList<string> roots, IEnumerable<string> otherInstallLocations)
    {
        if (Normalize(path) is not { } full)
            return false;

        var root = roots.Select(Normalize).OfType<string>()
            .Where(candidate => IsInside(full, candidate))
            .OrderByDescending(candidate => candidate.Length)
            .FirstOrDefault();
        if (root is null)
            return false;

        var parts = full[(root.Length + 1)..].Split('\\');
        if (SharedNames.Contains(parts[0], StringComparer.OrdinalIgnoreCase)
            && !(parts.Length > 1 && parts[0].Equals("Programs", StringComparison.OrdinalIgnoreCase)))
            return false;

        return !otherInstallLocations.Select(Normalize).OfType<string>().Any(other =>
            other.Equals(full, StringComparison.OrdinalIgnoreCase)
            || IsInside(other, full)
            // Instalado dentro da pasta de outro programa (plugin): a pasta é dele também.
            || (IsInside(full, other) && !roots.Select(Normalize).Contains(other, StringComparer.OrdinalIgnoreCase)));
    }

    public static bool IsInside(string path, string parent) =>
        path.Length > parent.Length + 1 && path.StartsWith(parent + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>Caminho absoluto sem barra final; nulo para vazio, relativo, de rede ou raiz de disco.</summary>
    public static string? Normalize(string? path)
    {
        var trimmed = path?.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(trimmed) || !Path.IsPathFullyQualified(trimmed) || trimmed.StartsWith(@"\\", StringComparison.Ordinal))
            return null;

        try
        {
            var full = Path.GetFullPath(trimmed).TrimEnd('\\');
            return full.Length > 3 ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return null;
        }
    }
}
