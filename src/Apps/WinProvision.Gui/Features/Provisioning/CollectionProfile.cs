using System.Text.Json;
using WinProvision.Engine.Base.Bundles;
using WinProvision.Providers.Provisioning.Profile;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>Converte uma coleção de pacotes (<c>.ubundle</c> ou <c>winget export</c>) em programas do perfil.</summary>
internal static class CollectionProfile
{
    /// <summary>Nulo quando o perfil não tem o gerenciador da entrada.</summary>
    public static ProfilePackage? ToPackage(BundleEntry entry)
    {
        var provider = entry.ProviderId switch
        {
            "winget" => "winget",
            "chocolatey" or "choco" => "choco",
            "msstore" or "store" => "store",
            _ => null,
        };
        return provider is null || string.IsNullOrWhiteSpace(entry.PackageId)
            ? null
            : new ProfilePackage { Provider = provider, Id = entry.PackageId, DisplayName = string.IsNullOrWhiteSpace(entry.Name) ? null : entry.Name };
    }

    /// <summary>Perfil só com os programas, e o nome do que ficou de fora. Das opções de instalação, o perfil guarda o escopo.</summary>
    public static (ProvisioningProfile Profile, IReadOnlyList<string> Skipped) Create(PackageBundle bundle)
    {
        var profile = new ProvisioningProfile { SchemaVersion = ProvisioningProfile.CurrentSchemaVersion };
        var skipped = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in bundle.Entries)
        {
            if (ToPackage(entry) is not { } package)
            {
                skipped.Add(entry.Name ?? entry.PackageId);
                continue;
            }

            package.Scope = Scope(entry.InstallationOptions);
            if (seen.Add($"{package.Provider}/{package.Id}"))
                profile.Software.Packages.Add(package);
        }

        skipped.AddRange(bundle.Incompatible.Select(item => item.Name));
        return (profile, skipped);
    }

    private static string? Scope(string? installationOptions)
    {
        if (installationOptions is null)
            return null;
        using var options = JsonDocument.Parse(installationOptions);
        return options.RootElement.TryGetProperty("InstallationScope", out var scope) && scope.ValueKind == JsonValueKind.String
            && scope.GetString() is "user" or "machine"
            ? scope.GetString()
            : null;
    }
}
