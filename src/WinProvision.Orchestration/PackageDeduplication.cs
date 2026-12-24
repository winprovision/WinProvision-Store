using System.Text;
using WinProvision.Contracts.Packages;

namespace WinProvision.Orchestration;

/// <summary>
/// Deduplicação por prioridade (espelhando <c>Descobrir</c>: WinGet &gt; Microsoft Store &gt; demais provedores)
/// para evitar o mesmo aplicativo aparecer duas vezes em Pacotes Instalados e Atualizações
/// quando WinGet (fonte <c>msstore</c> ou entrada <c>MSIX\...</c>) e Microsoft Store reportam o mesmo item.
/// Nunca colapsa dois pacotes distintos dentro do mesmo provedor.
/// </summary>
public static class PackageDeduplication
{
    /// <summary>Ordem de prioridade entre provedores (igual ao <c>SearchPriority</c> de Descobrir).</summary>
    public static readonly string[] PriorityOrder =
    [
        ProviderIds.WinGet,
        ProviderIds.MicrosoftStore,
        ProviderIds.Chocolatey,
        ProviderIds.PowerShell7,
        ProviderIds.WindowsPowerShell,
        ProviderIds.InstallerPackages,
    ];

    public static int GetProviderRank(string providerId)
    {
        var idx = Array.IndexOf(PriorityOrder, providerId.ToLowerInvariant());
        return idx >= 0 ? idx : PriorityOrder.Length;
    }

    /// <summary>
    /// Remove duplicatas exatas (<c>ProviderId</c> + <c>PackageId</c>) e duplicatas cruzadas entre
    /// <c>winget</c> e <c>msstore</c>, preservando o item do provedor de maior prioridade.
    /// Quando o mesmo aplicativo vem dos dois provedores em Atualizações e apenas um informa versão
    /// concreta (não <c>Unknown</c>), mantém o que traz a versão conhecida.
    /// </summary>
    public static List<InstalledPackage> DeduplicateInstalled(IEnumerable<InstalledPackage> packages)
    {
        ArgumentNullException.ThrowIfNull(packages);

        // Ordena por prioridade do provedor (WinGet antes de Microsoft Store), mantendo estável dentro do mesmo provedor.
        var ordered = packages
            .OrderBy(p => GetProviderRank(p.Identity.ProviderId))
            .ToList();

        var result = new List<InstalledPackage>(ordered.Count);
        var exactSeen = new HashSet<(string Provider, string Id)>();

        // Índices apenas para equivalência cruzada WinGet <-> Microsoft Store.
        var storeKeyToIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var nameKeyToIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var package in ordered)
        {
            var provider = package.Identity.ProviderId.ToLowerInvariant();
            var id = package.Identity.PackageId.ToLowerInvariant();
            if (!exactSeen.Add((provider, id)))
                continue;

            var isWinGetOrStore = provider == ProviderIds.WinGet || provider == ProviderIds.MicrosoftStore;
            if (!isWinGetOrStore)
            {
                result.Add(package);
                continue;
            }

            var canonicalId = ExtractCanonicalStoreOrFamilyId(package.Identity);
            var normalizedName = NormalizeName(package.Name);

            var existingIndex = -1;
            if (canonicalId is not null && storeKeyToIndex.TryGetValue(canonicalId, out var byId))
                existingIndex = byId;
            else if (normalizedName.Length >= 3 && nameKeyToIndex.TryGetValue(normalizedName, out var byName))
                existingIndex = byName;

            if (existingIndex >= 0)
            {
                var existing = result[existingIndex];
                // Só colapsa quando os provedores são diferentes (WinGet vs Microsoft Store).
                if (!string.Equals(existing.Identity.ProviderId, package.Identity.ProviderId, StringComparison.OrdinalIgnoreCase))
                {
                    if (ShouldReplaceForVersionInfo(existing, package))
                        result[existingIndex] = package;

                    // Garante que as chaves do item substituído/mesclado apontem para a mesma posição.
                    if (canonicalId is not null)
                        storeKeyToIndex.TryAdd(canonicalId, existingIndex);
                    if (normalizedName.Length >= 3)
                        nameKeyToIndex.TryAdd(normalizedName, existingIndex);
                    continue;
                }
            }

            var newIndex = result.Count;
            result.Add(package);
            if (canonicalId is not null)
                storeKeyToIndex.TryAdd(canonicalId, newIndex);
            if (normalizedName.Length >= 3)
                nameKeyToIndex.TryAdd(normalizedName, newIndex);
        }

        return result;
    }

    /// <summary>
    /// Extrai um identificador canônico comparável entre WinGet e Microsoft Store:
    /// - ID de produto da Store (ex.: <c>9NKSQGP7F2NH</c>)
    /// - <c>PackageFamilyName</c> de entradas <c>MSIX\Nome_Versao_Arq_Res_PublisherId</c>
    /// </summary>
    public static string? ExtractCanonicalStoreOrFamilyId(PackageIdentity identity)
    {
        var raw = identity.PackageId.Trim();
        if (raw.Length == 0)
            return null;

        // WinGet lista apps MSIX no formato "MSIX\Nome_Versao_Arq_ResId_PublisherId".
        if (raw.StartsWith("MSIX\\", StringComparison.OrdinalIgnoreCase))
        {
            var fullName = raw[5..];
            var parts = fullName.Split('_');
            if (parts.Length >= 5 && parts[0].Length > 0 && parts[^1].Length > 0)
                return $"pfn:{parts[0]}_{parts[^1]}".ToLowerInvariant();
            return null;
        }

        // PackageFamilyName vindo da Store (Nome_PublisherId com 2 partes).
        if (identity.ProviderId.Equals(ProviderIds.MicrosoftStore, StringComparison.OrdinalIgnoreCase))
        {
            var parts = raw.Split('_');
            if (parts.Length == 2 && parts[0].Contains('.', StringComparison.Ordinal) && parts[1].Length >= 8)
                return $"pfn:{raw}".ToLowerInvariant();
        }

        // ID de produto da Microsoft Store (ex.: 9NKSQGP7F2NH ou XP9KHM4BK9FZ7Q).
        var isFromStore = identity.ProviderId.Equals(ProviderIds.MicrosoftStore, StringComparison.OrdinalIgnoreCase)
            || string.Equals(identity.Source, "msstore", StringComparison.OrdinalIgnoreCase);
        if (isFromStore && IsStoreProductId(raw))
            return $"store:{raw.ToLowerInvariant()}";

        return null;
    }

    public static string NormalizeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return string.Empty;

        var sb = new StringBuilder(name.Length);
        var lastWasSpace = false;
        foreach (var ch in name.Trim())
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
                lastWasSpace = false;
            }
            else if (!lastWasSpace && sb.Length > 0)
            {
                sb.Append(' ');
                lastWasSpace = true;
            }
        }

        return sb.ToString().TrimEnd();
    }

    private static bool IsStoreProductId(string value)
    {
        if (value.Length is < 10 or > 16)
            return false;

        foreach (var ch in value)
        {
            if (!char.IsAsciiLetterOrDigit(ch))
                return false;
        }

        return value[0] == '9' || value.StartsWith("XP", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ShouldReplaceForVersionInfo(InstalledPackage existing, InstalledPackage candidate) =>
        IsUnknown(existing.AvailableVersion) && !IsUnknown(candidate.AvailableVersion);

    private static bool IsUnknown(string? version) =>
        string.IsNullOrWhiteSpace(version) || version.Equals("Unknown", StringComparison.OrdinalIgnoreCase);
}
