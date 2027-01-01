using System.Buffers;
using System.Net;
using System.Net.Sockets;
using WinProvision.Contracts.Provisioning;

namespace WinProvision.Providers.Provisioning.Profile;

public static class ProvisioningProfileValidator
{
    private static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".bmp"];
    private static readonly SearchValues<char> InvalidNameChars = SearchValues.Create("<>:\"|?*\\/");

    /// <summary>Ajustes do catálogo aceitos em <c>system.tweaks</c>: os que têm campo próprio no perfil ficam de fora.</summary>
    public static IReadOnlyList<WindowsTweak> ProfileTweaks { get; } =
        [.. WindowsCatalogs.Tweaks.Where(t => t.Id is not ("EnableLongPaths" or "AllowPowerShellScripts"))];

    public static string UnsupportedVersionMessage =>
        $"schemaVersion deve ser {ProvisioningProfile.CurrentSchemaVersion}: perfis de outra versão não são lidos, recrie o perfil.";

    /// <summary>Todos os problemas encontrados; lista vazia significa perfil válido.</summary>
    public static IReadOnlyList<string> Validate(ProvisioningProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var errors = new List<string>();

        if (profile.SchemaVersion != ProvisioningProfile.CurrentSchemaVersion)
            errors.Add(UnsupportedVersionMessage);

        if (profile.Appearance is { } appearance)
            ValidateAppearance(appearance, errors);
        if (profile.System is { } system)
            ValidateSystem(system, errors);

        return errors;
    }

    private static void ValidateDevice(SystemSection system, List<string> errors)
    {
        if (system.ComputerName is { } name && !MachineSettingsApplier.IsComputerName(name))
            errors.Add("system.computerName aceita até 15 letras, números ou hífens, e não pode ser só números.");
        if (system.PowerTimeouts is { } times
            && new[] { times.DisplayOnAc, times.DisplayOnBattery, times.SleepOnAc, times.SleepOnBattery }
                .Any(minutes => minutes is < 0 or > PowerTimeoutsSection.MaxMinutes))
            errors.Add($"system.powerTimeouts deve ficar entre 0 e {PowerTimeoutsSection.MaxMinutes} minutos.");
        if (system.Oem is { } oem
            && new[] { oem.Manufacturer, oem.Model, oem.SupportUrl, oem.SupportPhone }
                .Any(value => value is not null && (value.Length > OemSection.MaxLength || value.Any(char.IsControl))))
            errors.Add($"system.oem aceita textos de até {OemSection.MaxLength} caracteres, em uma linha.");
    }

    public const int MinFontSize = 8;
    public const int MaxFontSize = 32;

    private static void ValidateTerminal(TerminalSection terminal, List<string> errors)
    {
        if (terminal.FontSize is < MinFontSize or > MaxFontSize)
            errors.Add($"system.terminal.fontSize deve ficar entre {MinFontSize} e {MaxFontSize}.");
        if (new[] { terminal.DefaultProfile, terminal.ColorScheme, terminal.FontFace }
            .Any(text => text is not null && (string.IsNullOrWhiteSpace(text) || text.Any(char.IsControl))))
            errors.Add("system.terminal: defaultProfile, colorScheme e fontFace não podem ficar vazios.");
    }

    private static void ValidateEnvironment(List<EnvironmentVariableItem> items, List<string> errors)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < items.Count; i++)
        {
            var at = $"system.environmentVariables[{i}]";
            if (items[i] is not { } item || !IsVariableName(item.Name))
                errors.Add($"{at}.name não pode ficar vazio nem conter '='.");
            else if (item.Name!.Equals("Path", StringComparison.OrdinalIgnoreCase))
                errors.Add($"{at}: a variável Path não é aceita, porque o valor substituiria o Path inteiro do Windows.");
            else if (string.IsNullOrEmpty(item.Value) || item.Value.Length > 32767 || item.Value.Contains('\0'))
                errors.Add($"{at}.value não pode ficar vazio.");
            else if (!Enum.IsDefined(item.Scope))
                errors.Add($"{at}.scope deve ser User ou Machine.");
            else if (!seen.Add($"{item.Scope}:{item.Name}"))
                errors.Add($"{at} está repetida.");
        }
    }

    public static bool IsVariableName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 255 && !name.Contains('=') && !name.Any(char.IsControl);

    private static void ValidateAssociations(List<FileAssociationItem> items, List<string> errors)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < items.Count; i++)
        {
            var at = $"system.fileAssociations[{i}]";
            if (items[i] is not { } item || !IsExtension(item.Extension))
                errors.Add($"{at}.extension deve ter o formato .ext.");
            else if (string.IsNullOrWhiteSpace(item.ProgId) || item.ProgId.Any(char.IsControl))
                errors.Add($"{at}.progId não pode ficar vazio.");
            else if (item.ApplicationName?.Any(char.IsControl) == true)
                errors.Add($"{at}.applicationName é inválido.");
            else if (!seen.Add(item.Extension!))
                errors.Add($"{at} está repetida.");
        }
    }

    /// <summary>Acrescenta o ponto inicial e usa minúsculas.</summary>
    public static string NormalizeExtension(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var trimmed = value.Trim().ToLowerInvariant();
        return trimmed.Length == 0 || trimmed[0] == '.' ? trimmed : "." + trimmed;
    }

    public static bool IsExtension(string? value) =>
        value is ['.', _, ..]
        && !value.AsSpan().ContainsAny(InvalidNameChars)
        && !value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c));

    private static void ValidateDrives(List<NetworkDriveItem> items, List<string> errors)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < items.Count; i++)
        {
            var at = $"system.networkDrives[{i}]";
            if (items[i] is not { } item || !IsDriveLetter(item.Letter))
                errors.Add($"{at}.letter deve ficar entre D: e Z:.");
            else if (!IsUncPath(item.Path))
                errors.Add($"{at}.path deve ter o formato \\\\servidor\\compartilhamento.");
            else if (item.Label?.Any(char.IsControl) == true)
                errors.Add($"{at}.label é inválido.");
            else if (!seen.Add(item.Letter!))
                errors.Add($"{at}: a letra está repetida.");
        }
    }

    public static bool IsDriveLetter(string? value) =>
        value is [var letter, ':'] && char.ToUpperInvariant(letter) is >= 'D' and <= 'Z';

    public static bool IsUncPath(string? value)
    {
        if (value is null || !value.StartsWith(@"\\", StringComparison.Ordinal))
            return false;
        var parts = value[2..].TrimEnd('\\').Split('\\');
        // "?" e "." são caminhos de dispositivo; como contêm caracteres proibidos ou são só pontos, caem aqui.
        return parts.Length >= 2 && parts.All(IsSafeFileName);
    }

    private static void ValidateAppearance(AppearanceSection appearance, List<string> errors)
    {
        if (appearance.Wallpaper is { } wallpaper)
            ValidateWallpaper(wallpaper, errors);

        if (appearance.Theme is { } theme)
        {
            if (!Enum.IsDefined(theme.AppsMode) || !Enum.IsDefined(theme.SystemMode))
                errors.Add("appearance.theme: modo inválido (SystemDefault, Light ou Dark).");
            if (theme.AccentColorHex is { } color && !IsHexColor(color))
                errors.Add("appearance.theme.accentColorHex deve ter o formato #RRGGBB.");
        }

        if (appearance.Taskbar is { } taskbar
            && ((taskbar.Alignment is { } alignment && !Enum.IsDefined(alignment))
                || (taskbar.Search is { } search && !Enum.IsDefined(search))))
        {
            errors.Add("appearance.taskbar: alignment (Left ou Center) ou search (Hidden, Icon, Box ou IconAndLabel) inválido.");
        }

        ValidateIds("appearance.desktopIcons", appearance.DesktopIcons, WindowsCatalogs.DesktopIcons.Select(i => i.Id), errors);
        ValidateIds("appearance.startMenu.folders", appearance.StartMenu?.Folders, WindowsCatalogs.StartFolders.Select(f => f.Id), errors);
        if (appearance.VisualEffects is { } effects)
        {
            if (!Enum.IsDefined(effects.Mode))
                errors.Add("appearance.visualEffects.mode inválido (BestAppearance, BestPerformance ou Custom).");
            ValidateIds("appearance.visualEffects.effects", effects.Effects, WindowsCatalogs.VisualEffects, errors);
        }

        if (appearance.LockScreen?.Image is { } image)
            ValidateImage(image, "appearance.lockScreen.image", errors);
    }

    private static void ValidateSystem(SystemSection system, List<string> errors)
    {
        if (system.PowerPlan is { } plan && !Enum.IsDefined(plan))
            errors.Add("system.powerPlan inválido (Balanced, HighPerformance ou PowerSaver).");
        if (system.PowerShellExecutionPolicy is { } policy && !Enum.IsDefined(policy))
            errors.Add("system.powerShellExecutionPolicy deve ser RemoteSigned.");
        if (system.Dns is { } dns)
            ValidateDns(dns, errors);
        if (system.Terminal is { } terminal)
            ValidateTerminal(terminal, errors);
        ValidateEnvironment(system.EnvironmentVariables ?? [], errors);
        ValidateAssociations(system.FileAssociations ?? [], errors);
        ValidateDrives(system.NetworkDrives ?? [], errors);
        ValidateDevice(system, errors);
        ValidateIds("system.tweaks", system.Tweaks, ProfileTweaks.Select(t => t.Id), errors);
        ValidateIds("system.removedApps", system.RemovedApps, WindowsCatalogs.Apps.Select(a => a.Id), errors);
        if (system.Keyboard is { } keyboard)
            ValidateKeyboard(keyboard, errors);
    }

    private static void ValidateKeyboard(KeyboardSection keyboard, List<string> errors)
    {
        if (new[] { keyboard.NumLock, keyboard.CapsLock, keyboard.ScrollLock }.Any(key => key is { } state && !Enum.IsDefined(state)))
            errors.Add("system.keyboard: numLock, capsLock e scrollLock aceitam On, Off ou Disabled.");
        if (keyboard.StickyKeys is not { } sticky)
            return;
        if (!Enum.IsDefined(sticky.Mode))
            errors.Add("system.keyboard.stickyKeys.mode inválido (Disabled ou Custom).");
        ValidateIds("system.keyboard.stickyKeys.flags", sticky.Flags, WindowsCatalogs.StickyKeyFlags, errors);
    }

    private static void ValidateIds(string field, List<string>? ids, IEnumerable<string> catalog, List<string> errors)
    {
        if (ids is null)
            return;
        var known = catalog.ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < ids.Count; i++)
        {
            if (ids[i] is not { } id || !known.Contains(id))
                errors.Add($"{field}[{i}]: id desconhecido '{ids[i]}'.");
            else if (!seen.Add(id))
                errors.Add($"{field}[{i}]: id repetido '{id}'.");
        }
    }

    private static void ValidateDns(DnsSection dns, List<string> errors)
    {
        if (dns.Preset is not { } preset)
            return;
        if (!Enum.IsDefined(preset))
            errors.Add("system.dns.preset inválido (Automatic, Cloudflare, Google, Quad9 ou Custom).");
        if (preset != DnsPreset.Custom)
            return;
        if (!IsDnsAddress(dns.Primary))
            errors.Add("system.dns.primary deve ser um endereço IPv4 ou IPv6.");
        if (!string.IsNullOrEmpty(dns.Secondary) && !IsDnsAddress(dns.Secondary))
            errors.Add("system.dns.secondary deve ser um endereço IPv4 ou IPv6.");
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
            errors.Add("appearance.wallpaper.mode inválido (None, Single ou Slideshow).");
        if (!Enum.IsDefined(wallpaper.Fit))
            errors.Add("appearance.wallpaper.fit inválido (Fill, Fit, Stretch, Tile, Center ou Span).");
        if (wallpaper.SlideshowIntervalMinutes is <= 0 or > 10080)
            errors.Add("appearance.wallpaper.slideshowIntervalMinutes deve ficar entre 1 e 10080.");

        var items = wallpaper.Items ?? [];
        if (wallpaper.Mode == WallpaperMode.Single && items.Count != 1)
            errors.Add("appearance.wallpaper.mode Single exige exatamente uma imagem.");
        if (wallpaper.Mode == WallpaperMode.Slideshow && items.Count == 0)
            errors.Add("appearance.wallpaper.mode Slideshow exige ao menos uma imagem.");

        for (var i = 0; i < items.Count; i++)
            ValidateImage(items[i], $"appearance.wallpaper.items[{i}]", errors);
    }

    private static void ValidateImage(WallpaperItem? item, string at, List<string> errors)
    {
        if (item is null || (item.RelativePath is null && item.RemoteRef is null))
        {
            errors.Add($"{at} exige relativePath ou remoteRef.");
            return;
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
