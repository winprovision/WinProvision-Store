using System.Buffers;
using System.Net;
using System.Net.Sockets;

namespace WinProvision.Providers.Provisioning.Profile;

public static class ProvisioningProfileValidator
{
    private static readonly string[] Providers = ["winget", "choco", "store"];
    private static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".bmp"];
    private static readonly SearchValues<char> InvalidNameChars = SearchValues.Create("<>:\"|?*\\/");

    /// <summary>Todos os problemas encontrados; lista vazia significa perfil válido.</summary>
    public static IReadOnlyList<string> Validate(ProvisioningProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var errors = new List<string>();

        if (profile.SchemaVersion != ProvisioningProfile.CurrentSchemaVersion)
            errors.Add($"schemaVersion deve ser {ProvisioningProfile.CurrentSchemaVersion}.");

        if (profile.Wallpaper is { } wallpaper)
            ValidateWallpaper(wallpaper, errors);

        if (profile.Theme is { } theme)
        {
            if (!Enum.IsDefined(theme.AppsMode) || !Enum.IsDefined(theme.SystemMode))
                errors.Add("theme: modo inválido (SystemDefault, Light ou Dark).");
            if (theme.AccentColorHex is { } color && !IsHexColor(color))
                errors.Add("theme.accentColorHex deve ter o formato #RRGGBB.");
        }

        if (profile.Taskbar is { } taskbar
            && ((taskbar.Alignment is { } alignment && !Enum.IsDefined(alignment))
                || (taskbar.Search is { } search && !Enum.IsDefined(search))))
        {
            errors.Add("taskbar: alignment (Left ou Center) ou search (Hidden, Icon, Box ou IconAndLabel) inválido.");
        }

        if (profile.Explorer?.PowerPlan is { } plan && !Enum.IsDefined(plan))
            errors.Add("explorer.powerPlan inválido (Balanced, HighPerformance ou PowerSaver).");

        if (profile.System is { } system)
            ValidateSystem(system, errors);

        var packages = profile.Packages ?? [];
        for (var i = 0; i < packages.Count; i++)
        {
            var package = packages[i];
            if (package is null)
            {
                errors.Add($"packages[{i}] está vazio.");
                continue;
            }

            if (!Providers.Contains(package.Provider, StringComparer.Ordinal))
                errors.Add($"packages[{i}].provider deve ser winget, choco ou store.");

            // O ID vira argumento de linha de comando: nada de vazio, opção disfarçada, espaços ou aspas.
            if (string.IsNullOrWhiteSpace(package.Id))
                errors.Add($"packages[{i}].id não pode ficar vazio.");
            else if (package.Id[0] is '-' or '/' || package.Id.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '"' or '\''))
                errors.Add($"packages[{i}].id contém caracteres não permitidos.");

            if (package.Scope is not (null or "user" or "machine"))
                errors.Add($"packages[{i}].scope deve ser user ou machine.");
        }

        return errors;
    }

    private static void ValidateSystem(SystemSection system, List<string> errors)
    {
        if (system.PowerShellExecutionPolicy is { } policy && !Enum.IsDefined(policy))
            errors.Add("system.powerShellExecutionPolicy deve ser RemoteSigned.");
        if (system.DnsPreset is not { } preset)
            return;
        if (!Enum.IsDefined(preset))
            errors.Add("system.dnsPreset inválido (Automatic, Cloudflare, Google, Quad9 ou Custom).");
        if (preset != DnsPreset.Custom)
            return;
        if (!IsDnsAddress(system.DnsPrimary))
            errors.Add("system.dnsPrimary deve ser um endereço IPv4 ou IPv6.");
        if (!string.IsNullOrEmpty(system.DnsSecondary) && !IsDnsAddress(system.DnsSecondary))
            errors.Add("system.dnsSecondary deve ser um endereço IPv4 ou IPv6.");
    }

    /// <summary>Endereço completo: <see cref="IPAddress.TryParse(string, out IPAddress)"/> sozinho aceita "1" como IPv4.</summary>
    public static bool IsDnsAddress(string? value) =>
        value is not null
        && value.All(c => char.IsAsciiHexDigit(c) || c is '.' or ':')
        && IPAddress.TryParse(value, out var address)
        && (address.AddressFamily == AddressFamily.InterNetworkV6 || value.Count(c => c == '.') == 3);

    private static void ValidateWallpaper(WallpaperSection wallpaper, List<string> errors)
    {
        if (!Enum.IsDefined(wallpaper.Mode))
            errors.Add("wallpaper.mode inválido (None, Single ou Slideshow).");
        if (!Enum.IsDefined(wallpaper.Fit))
            errors.Add("wallpaper.fit inválido (Fill, Fit, Stretch, Tile, Center ou Span).");
        if (wallpaper.SlideshowIntervalMinutes is <= 0 or > 10080)
            errors.Add("wallpaper.slideshowIntervalMinutes deve ficar entre 1 e 10080.");

        var items = wallpaper.Items ?? [];
        if (wallpaper.Mode == WallpaperMode.Single && items.Count != 1)
            errors.Add("wallpaper.mode Single exige exatamente uma imagem.");
        if (wallpaper.Mode == WallpaperMode.Slideshow && items.Count == 0)
            errors.Add("wallpaper.mode Slideshow exige ao menos uma imagem.");

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var at = $"wallpaper.items[{i}]";
            if (item is null || (item.RelativePath is null && item.RemoteRef is null))
            {
                errors.Add($"{at} exige relativePath ou remoteRef.");
                continue;
            }

            if (item.RelativePath is { } path && !IsSafeRelativePath(path))
                errors.Add($"{at}.relativePath deve ser um caminho relativo sem '..'.");
            if (item.RemoteRef is { } remote && !GitHubFileRef.TryParse(remote, out _))
                errors.Add($"{at}.remoteRef deve ter o formato owner/repo/caminho[@ref].");
            if (item.FileName is { } name && !IsSafeFileName(name))
                errors.Add($"{at}.fileName deve ser apenas um nome de arquivo.");
            if (item.Sha256 is { } hash && !(hash.Length == 64 && hash.All(char.IsAsciiHexDigit)))
                errors.Add($"{at}.sha256 deve ter 64 dígitos hexadecimais.");
            if (!ImageExtensions.Contains(Path.GetExtension(TargetName(item)), StringComparer.OrdinalIgnoreCase))
                errors.Add($"{at} deve apontar para uma imagem {string.Join(", ", ImageExtensions)}.");
        }
    }

    /// <summary>Nome do arquivo de destino: <c>fileName</c> ou o último segmento da referência.</summary>
    internal static string TargetName(WallpaperItem item)
    {
        if (item.FileName is { Length: > 0 } name)
            return name;

        var reference = item.RelativePath
            ?? (GitHubFileRef.TryParse(item.RemoteRef, out var remote) ? remote.Path : string.Empty);
        return reference.Split('/', '\\')[^1];
    }

    public static bool IsHexColor(string value) =>
        value is ['#', .. var digits] && digits.Length == 6 && digits.All(char.IsAsciiHexDigit);

    public static bool IsSafeRelativePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path))
            return false;

        return path.Split('/', '\\').All(IsSafeFileName);
    }

    /// <summary>Um único segmento: sem separadores, <c>..</c>, fluxos alternativos ou ponto/espaço no fim.</summary>
    private static bool IsSafeFileName(string name) =>
        !string.IsNullOrWhiteSpace(name)
        && !name.AsSpan().ContainsAny(InvalidNameChars)
        && !name.Any(char.IsControl)
        && name[^1] is not ('.' or ' ');
}
