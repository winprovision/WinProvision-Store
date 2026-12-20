namespace WinProvision.Providers.Provisioning.Profile;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1720", Justification = "Nome definido pelo schema do perfil.")]
public enum WallpaperMode { None, Single, Slideshow }

public enum WallpaperFit { Fill, Fit, Stretch, Tile, Center, Span }

public enum ThemeMode { SystemDefault, Light, Dark }

// Propriedades com "set" (não "init"): o gerador de código do System.Text.Json sobrescreveria os padrões de "init".

/// <summary>Perfil declarativo de provisionamento (<c>profile.json</c>). Não carrega segredos nem imagens embutidas.</summary>
public sealed class ProvisioningProfile
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; }
    public ProfileMetadata? Metadata { get; set; }
    public WallpaperSection? Wallpaper { get; set; }
    public ThemeSection? Theme { get; set; }
    public List<ProfilePackage> Packages { get; set; } = [];
}

public sealed class ProfileMetadata
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }
}

public sealed class WallpaperSection
{
    public const int DefaultIntervalMinutes = 30;

    public WallpaperMode Mode { get; set; }
    public WallpaperFit Fit { get; set; }
    public List<WallpaperItem> Items { get; set; } = [];
    public int SlideshowIntervalMinutes { get; set; } = DefaultIntervalMinutes;
    public bool Shuffle { get; set; }

    /// <summary>Controla a política <c>NoChangingWallPaper</c>; <c>false</c> remove o bloqueio.</summary>
    public bool LockChanges { get; set; }
}

/// <summary>Referência a uma imagem: caminho relativo ao perfil ou <c>owner/repo/caminho[@ref]</c> no GitHub.</summary>
public sealed class WallpaperItem
{
    public string? RelativePath { get; set; }
    public string? FileName { get; set; }
    public string? Sha256 { get; set; }
    public string? RemoteRef { get; set; }
}

public sealed class ThemeSection
{
    public ThemeMode AppsMode { get; set; }
    public ThemeMode SystemMode { get; set; }
    public string? AccentColorHex { get; set; }
    public bool? EnableTransparency { get; set; }
}

public sealed class ProfilePackage
{
    /// <summary><c>winget</c>, <c>choco</c> ou <c>store</c>.</summary>
    public string? Provider { get; set; }
    public string? Id { get; set; }
    public string? DisplayName { get; set; }

    /// <summary><c>user</c>, <c>machine</c> ou ausente.</summary>
    public string? Scope { get; set; }
}
