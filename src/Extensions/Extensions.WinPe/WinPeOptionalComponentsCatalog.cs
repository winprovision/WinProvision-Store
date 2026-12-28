using System.Diagnostics.CodeAnalysis;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;

namespace WinProvision.Extensions.WinPe;

/// <summary>
/// Catálogo dos componentes opcionais (<c>WinPE_OCs</c>) do Windows ADK com resolução de dependências em ordem de instalação.
/// </summary>
public static class WinPeOptionalComponentsCatalog
{
    /// <summary>Todos os componentes opcionais suportados (exclui <c>WinPE-WiFi-Package</c> e fontes CJK).</summary>
    public static IReadOnlyList<WinPeOptionalComponent> All { get; } =
    [
        new(WinPeOptionalComponentIds.Wmi,
            "Base WMI/CIM (hardware, BIOS, bateria e pré-requisito de Storage, PowerShell e BitLocker).",
            [],
            EnabledByDefault: true),
        new(WinPeOptionalComponentIds.NetFx,
            "Subconjunto .NET Framework no WinPE (exigido pelo PowerShell 5.1).",
            [WinPeOptionalComponentIds.Wmi],
            EnabledByDefault: true),
        new(WinPeOptionalComponentIds.Scripting,
            "Windows Script Host (cscript/wscript); pré-requisito do PowerShell e de HTA.",
            [],
            EnabledByDefault: true),
        new(WinPeOptionalComponentIds.PowerShell,
            "Windows PowerShell 5.1 no WinPE para diagnóstico e scripts.",
            [WinPeOptionalComponentIds.Wmi, WinPeOptionalComponentIds.NetFx, WinPeOptionalComponentIds.Scripting],
            EnabledByDefault: true),
        new(WinPeOptionalComponentIds.StorageWmi,
            "Cmdlets e provedor WMI de armazenamento (Get-PhysicalDisk, Get-Disk, Get-Partition, Get-Volume).",
            [WinPeOptionalComponentIds.Wmi, WinPeOptionalComponentIds.NetFx, WinPeOptionalComponentIds.Scripting, WinPeOptionalComponentIds.PowerShell],
            EnabledByDefault: true),
        new(WinPeOptionalComponentIds.DismCmdlets,
            "Cmdlets DISM no PowerShell (Get-WindowsImage, Expand-WindowsImage, Add-WindowsDriver).",
            [WinPeOptionalComponentIds.Wmi, WinPeOptionalComponentIds.NetFx, WinPeOptionalComponentIds.Scripting, WinPeOptionalComponentIds.PowerShell],
            EnabledByDefault: true),
        new(WinPeOptionalComponentIds.SecureStartup,
            "Ferramentas BitLocker (manage-bde.exe) para detectar volumes criptografados.",
            [WinPeOptionalComponentIds.Wmi],
            EnabledByDefault: true),
        new(WinPeOptionalComponentIds.SecureBootCmdlets,
            "Cmdlets UEFI e Secure Boot (Confirm-SecureBootUEFI e diagnóstico de certificados).",
            [WinPeOptionalComponentIds.Wmi, WinPeOptionalComponentIds.NetFx, WinPeOptionalComponentIds.Scripting, WinPeOptionalComponentIds.PowerShell],
            EnabledByDefault: true),
        new(WinPeOptionalComponentIds.EnhancedStorage,
            "Suporte a discos com criptografia de hardware (TCG Opal / SED).",
            [],
            EnabledByDefault: true),
        new(WinPeOptionalComponentIds.Rndis,
            "Rede via adaptadores USB RNDIS / tethering USB em emergência.",
            [],
            EnabledByDefault: true),
        new(WinPeOptionalComponentIds.Dot3Svc,
            "Autenticação cabeada 802.1X em redes corporativas.",
            [],
            EnabledByDefault: false),
        new(WinPeOptionalComponentIds.Hta,
            "HTML Applications (mshta.exe) para interfaces ou scripts legados.",
            [WinPeOptionalComponentIds.Scripting],
            EnabledByDefault: false),
        new(WinPeOptionalComponentIds.Fmapi,
            "File Management API (recuperação de arquivos apagados).",
            [],
            EnabledByDefault: false),
        new(WinPeOptionalComponentIds.Pppoe,
            "Conexão de rede PPPoE direta no WinPE.",
            [],
            EnabledByDefault: false),
        new(WinPeOptionalComponentIds.WdsTools,
            "Ferramentas de cliente para Windows Deployment Services.",
            [],
            EnabledByDefault: false),
        new(WinPeOptionalComponentIds.Mdac,
            "Acesso OLE DB / ODBC a bancos de dados no WinPE.",
            [],
            EnabledByDefault: false),
        new(WinPeOptionalComponentIds.PmemCmdlets,
            "Gerenciamento de memória persistente (servidores).",
            [WinPeOptionalComponentIds.Wmi, WinPeOptionalComponentIds.NetFx, WinPeOptionalComponentIds.Scripting, WinPeOptionalComponentIds.PowerShell],
            EnabledByDefault: false),
        new(WinPeOptionalComponentIds.PlatformId,
            "Identificação de plataforma em cenários corporativos específicos.",
            [],
            EnabledByDefault: false),
        new(WinPeOptionalComponentIds.GamingPeripherals,
            "Suporte a periféricos específicos.",
            [],
            EnabledByDefault: false),
        new(WinPeOptionalComponentIds.HspDriver,
            "Driver Microsoft Pluton / HSP.",
            [],
            EnabledByDefault: false),
    ];

    /// <summary>Componentes ligados por padrão no perfil completo.</summary>
    public static IReadOnlyList<WinPeOptionalComponent> DefaultEnabled { get; } =
        [.. All.Where(c => c.EnabledByDefault)];

    private static readonly Dictionary<string, WinPeOptionalComponent> ById =
        All.ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);

    public static bool TryGet(string id, [NotNullWhen(true)] out WinPeOptionalComponent? component)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            component = null;
            return false;
        }

        return ById.TryGetValue(id.Trim(), out component);
    }

    public static bool IsKnown(string id) => TryGet(id, out _);

    /// <summary>
    /// Expande as dependências transitivas dos componentes informados e devolve a lista sem duplicatas em ordem válida de instalação.
    /// </summary>
    public static OperationResult<IReadOnlyList<WinPeOptionalComponent>> ResolveInstallOrder(IEnumerable<string> selectedIds)
    {
        ArgumentNullException.ThrowIfNull(selectedIds);
        return ResolveInstallOrder(selectedIds, ById);
    }

    internal static OperationResult<IReadOnlyList<WinPeOptionalComponent>> ResolveInstallOrder(
        IEnumerable<string> selectedIds,
        IReadOnlyDictionary<string, WinPeOptionalComponent> catalog)
    {
        var ordered = new List<WinPeOptionalComponent>();
        var state = new Dictionary<string, VisitState>(StringComparer.OrdinalIgnoreCase);

        OperationResult? Visit(string id)
        {
            if (string.IsNullOrWhiteSpace(id) || !catalog.TryGetValue(id.Trim(), out var component))
                return OperationResult.Fail(OperationErrorCode.InvalidArgument, $"Componente opcional WinPE desconhecido: '{id}'.");

            if (state.TryGetValue(component.Id, out var current))
            {
                if (current == VisitState.Visited)
                    return null;
                return OperationResult.Fail(
                    OperationErrorCode.InvalidArgument,
                    $"Dependência circular detectada envolvendo o componente '{component.Id}'.");
            }

            state[component.Id] = VisitState.Visiting;
            foreach (var dependency in component.Dependencies)
            {
                if (Visit(dependency) is { } failure)
                    return failure;
            }

            state[component.Id] = VisitState.Visited;
            ordered.Add(component);
            return null;
        }

        foreach (var id in selectedIds)
        {
            if (Visit(id) is { } failure)
                return OperationResults.Fail<IReadOnlyList<WinPeOptionalComponent>>(failure.ErrorCode, failure.Message ?? "Falha ao resolver componentes.");
        }

        return OperationResults.Ok<IReadOnlyList<WinPeOptionalComponent>>(ordered);
    }

    private enum VisitState
    {
        Visiting,
        Visited,
    }
}
