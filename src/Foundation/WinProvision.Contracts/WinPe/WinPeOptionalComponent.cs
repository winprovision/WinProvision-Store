namespace WinProvision.Contracts.WinPe;

/// <summary>
/// Identificadores canônicos dos componentes opcionais (<c>WinPE_OCs</c>) do Windows ADK suportados pelo WinProvision.
/// </summary>
public static class WinPeOptionalComponentIds
{
    public const string Wmi = "WinPE-WMI";
    public const string NetFx = "WinPE-NetFX";
    public const string Scripting = "WinPE-Scripting";
    public const string PowerShell = "WinPE-PowerShell";
    public const string StorageWmi = "WinPE-StorageWMI";
    public const string DismCmdlets = "WinPE-DismCmdlets";
    public const string SecureStartup = "WinPE-SecureStartup";
    public const string SecureBootCmdlets = "WinPE-SecureBootCmdlets";
    public const string EnhancedStorage = "WinPE-EnhancedStorage";
    public const string Rndis = "WinPE-RNDIS";
    public const string Dot3Svc = "WinPE-Dot3Svc";
    public const string Hta = "WinPE-HTA";
    public const string Fmapi = "WinPE-FMAPI";
    public const string Pppoe = "WinPE-PPPoE";
    public const string WdsTools = "WinPE-WDS-Tools";
    public const string Mdac = "WinPE-MDAC";
    public const string PmemCmdlets = "WinPE-PmemCmdlets";
    public const string PlatformId = "WinPE-PlatformId";
    public const string GamingPeripherals = "WinPE-GamingPeripherals";
    public const string HspDriver = "WinPE-HSP-Driver";

    /// <summary>Componentes ligados por padrão no perfil completo da imagem WinPE.</summary>
    public static IReadOnlyList<string> DefaultEnabled { get; } =
    [
        Wmi,
        NetFx,
        Scripting,
        PowerShell,
        StorageWmi,
        DismCmdlets,
        SecureStartup,
        SecureBootCmdlets,
        EnhancedStorage,
        Rndis,
    ];
}

/// <summary>Definição de um componente opcional (<c>WinPE_OCs</c>) do Windows ADK.</summary>
/// <param name="Id">Nome do pacote sem extensão (ex.: <c>WinPE-NetFX</c>).</param>
/// <param name="Description">Finalidade do componente.</param>
/// <param name="Dependencies">Identificadores dos componentes que precisam ser instalados antes.</param>
/// <param name="EnabledByDefault">Indica se o componente vem ligado no perfil completo padrão.</param>
public sealed record WinPeOptionalComponent(
    string Id,
    string Description,
    IReadOnlyList<string> Dependencies,
    bool EnabledByDefault)
{
    /// <summary>Nome do arquivo <c>.cab</c> base dentro de <c>WinPE_OCs</c>.</summary>
    public string CabFileName => $"{Id}.cab";
}
