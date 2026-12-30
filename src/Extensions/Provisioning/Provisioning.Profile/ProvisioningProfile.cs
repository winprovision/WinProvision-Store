namespace WinProvision.Providers.Provisioning.Profile;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1720", Justification = "Nome definido pelo schema do perfil.")]
public enum WallpaperMode { None, Single, Slideshow }

public enum WallpaperFit { Fill, Fit, Stretch, Tile, Center, Span }

public enum ThemeMode { SystemDefault, Light, Dark }

public enum TaskbarAlignment { Left, Center }

/// <summary>Os valores são os de <c>SearchboxTaskbarMode</c>.</summary>
public enum TaskbarSearch { Hidden, Icon, Box, IconAndLabel }

// Propriedades com "set" (não "init"): o gerador de código do System.Text.Json sobrescreveria os padrões de "init".

/// <summary>Perfil declarativo de provisionamento (<c>profile.json</c>). Não carrega segredos nem imagens embutidas.</summary>
public enum PowerPlan { Balanced, HighPerformance, PowerSaver }

public enum DnsPreset { Automatic, Cloudflare, Google, Quad9, Custom }

public enum PowerShellPolicy { RemoteSigned }

public enum EnvironmentScope { User, Machine }

public sealed class ProvisioningProfile
{
    /// <summary>Versão 2: seções agrupadas em <c>appearance</c>, <c>system</c> e <c>software</c>. Não há leitura da versão 1.</summary>
    public const int CurrentSchemaVersion = 2;

    public int SchemaVersion { get; set; }
    public ProfileMetadata? Metadata { get; set; }
    public AppearanceSection Appearance { get; set; } = new();
    public SystemSection System { get; set; } = new();

    /// <summary>
    /// Só para ler perfis gravados quando o perfil também instalava: a seção vazia é descartada na leitura; com programas
    /// ou Office, o perfil é recusado. Nunca é gravada.
    /// </summary>
    public LegacySoftwareSection? Software { get; set; }
}

/// <summary>Aparência do Windows: tema, papel de parede e barra de tarefas.</summary>
public sealed class AppearanceSection
{
    public ThemeSection? Theme { get; set; }
    public WallpaperSection? Wallpaper { get; set; }
    public TaskbarSection? Taskbar { get; set; }
}

/// <summary>Configuração da máquina e do usuário. Campo ausente não altera o Windows.</summary>
public sealed class SystemSection
{
    public ExplorerSection? Explorer { get; set; }
    public PowerPlan? PowerPlan { get; set; }
    public DnsSection? Dns { get; set; }
    public bool? LongPaths { get; set; }

    /// <summary>Aplicada só ao usuário atual.</summary>
    public PowerShellPolicy? PowerShellExecutionPolicy { get; set; }
    public TerminalSection? Terminal { get; set; }
    public List<EnvironmentVariableItem>? EnvironmentVariables { get; set; }
    public List<FileAssociationItem>? FileAssociations { get; set; }
    public List<NetworkDriveItem>? NetworkDrives { get; set; }
    public string? ComputerName { get; set; }
    public PowerTimeoutsSection? PowerTimeouts { get; set; }
    public ClockSection? Clock { get; set; }
    public OemSection? Oem { get; set; }
    public TempCleanupSection? TempCleanup { get; set; }
}

/// <summary>Restos de <c>software</c>: ver <see cref="ProvisioningProfile.Software"/>.</summary>
public sealed class LegacySoftwareSection
{
    public List<System.Text.Json.JsonElement>? Packages { get; set; }
    public System.Text.Json.JsonElement? Office { get; set; }
}

/// <summary>Arquivo citado pelo perfil: caminho relativo ao perfil ou <c>owner/repo/caminho[@ref]</c> no GitHub.</summary>
public class ProfileFileRef
{
    public string? RelativePath { get; set; }
    public string? RemoteRef { get; set; }
    public string? Sha256 { get; set; }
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
public sealed class WallpaperItem : ProfileFileRef
{
    public string? FileName { get; set; }
}

public sealed class ThemeSection
{
    public ThemeMode AppsMode { get; set; }
    public ThemeMode SystemMode { get; set; }
    public string? AccentColorHex { get; set; }
    public bool? EnableTransparency { get; set; }
}

/// <summary>Cada campo ausente mantém o que o Windows já tem.</summary>
public sealed class TaskbarSection
{
    public TaskbarAlignment? Alignment { get; set; }
    public TaskbarSearch? Search { get; set; }
    public bool? ShowTaskView { get; set; }
    public bool? ShowWidgets { get; set; }
    public bool? ShowClockSeconds { get; set; }
    public bool? AutoHide { get; set; }
}

/// <summary>Ambiente e Explorador. Campo ausente não altera o Windows.</summary>
public sealed class ExplorerSection
{
    public bool? ShowFileExtensions { get; set; }
    public bool? ShowHiddenFiles { get; set; }
    public bool? OpenExplorerToThisPc { get; set; }
}

/// <summary>DNS das placas de rede ativas. <c>primary</c> e <c>secondary</c> valem somente com <c>Custom</c>.</summary>
public sealed class DnsSection
{
    public DnsPreset? Preset { get; set; }
    public string? Primary { get; set; }
    public string? Secondary { get; set; }
}

/// <summary>Ajustes do Windows Terminal. Campo ausente mantém o <c>settings.json</c> do usuário.</summary>
public sealed class TerminalSection
{
    /// <summary><c>PowerShell</c>, <c>WindowsPowerShell</c>, <c>Cmd</c>, <c>Wsl</c>, nome do perfil ou GUID.</summary>
    public string? DefaultProfile { get; set; }
    public string? ColorScheme { get; set; }
    public string? FontFace { get; set; }
    public int? FontSize { get; set; }
}

public sealed class EnvironmentVariableItem
{
    public string? Name { get; set; }
    public string? Value { get; set; }
    public EnvironmentScope Scope { get; set; }
}

/// <summary>Uma linha do XML oficial de associações padrão importado pelo DISM.</summary>
public sealed class FileAssociationItem
{
    public string? Extension { get; set; }

    /// <summary>ProgID registrado, por exemplo <c>txtfile</c> ou <c>Applications\notepad++.exe</c>.</summary>
    public string? ProgId { get; set; }
    public string? ApplicationName { get; set; }
}

/// <summary>Sem senha: credenciais ficam no Gerenciador de Credenciais do Windows.</summary>
public sealed class NetworkDriveItem
{
    public string? Letter { get; set; }
    public string? Path { get; set; }
    public bool Persistent { get; set; } = true;
    public string? Label { get; set; }
}
