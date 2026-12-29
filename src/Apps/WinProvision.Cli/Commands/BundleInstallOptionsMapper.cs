using System.Text.Json;
using WinProvision.Contracts.Packages;
using WinProvision.Engine.Base.Bundles;

namespace WinProvision.Cli.Commands;

/// <summary>
/// Converte o objeto JSON <c>InstallationOptions</c> de um <c>.ubundle</c> (mesmos nomes de campo de
/// <c>BundlesService.FromJson</c>) em <see cref="InstallOptions"/> e <see cref="InstallRequest"/> sem reflexão (NativeAOT).
/// </summary>
internal static class BundleInstallOptionsMapper
{
    public static InstallRequest ToInstallRequest(BundleEntry entry)
    {
        var options = Parse(entry.InstallationOptions, entry.Version);
        var identity = new PackageIdentity(entry.ProviderId, entry.PackageId, entry.Source);
        return new InstallRequest(
            identity,
            Version: options.Version ?? entry.Version,
            Scope: options.Scope,
            Silent: options.Silent,
            CustomArguments: options.CustomArguments,
            Force: options.Force)
        {
            RunElevated = options.RunElevated,
            SkipHashCheck = options.SkipHashCheck,
            PreRelease = options.PreRelease,
            Architecture = options.Architecture,
            InstallLocation = options.InstallLocation,
            Options = options,
        };
    }

    public static InstallOptions Parse(string? json, string? fallbackVersion = null)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new InstallOptions(fallbackVersion);

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return new InstallOptions(fallbackVersion);
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return new InstallOptions(fallbackVersion);

            var root = doc.RootElement;
            string? Text(string field) =>
                root.TryGetProperty(field, out var prop) && prop.ValueKind == JsonValueKind.String
                && prop.GetString() is { Length: > 0 } value
                    ? value
                    : null;

            bool Flag(string field) =>
                root.TryGetProperty(field, out var prop) && prop.ValueKind == JsonValueKind.True;

            bool FlagOr(string field) =>
                !root.TryGetProperty(field, out var prop) || prop.ValueKind == JsonValueKind.Null || prop.ValueKind == JsonValueKind.True;

            string? Joined(string field)
            {
                if (!root.TryGetProperty(field, out var prop) || prop.ValueKind != JsonValueKind.Array)
                    return null;

                var parts = new List<string>();
                foreach (var item in prop.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } value)
                        parts.Add(value);
                }

                return parts.Count > 0 ? string.Join(' ', parts) : null;
            }

            var scope = Text("InstallationScope") switch
            {
                "user" => PackageScope.User,
                "machine" => PackageScope.Machine,
                _ => PackageScope.Default,
            };

            return new InstallOptions(
                Text("Version") ?? fallbackVersion,
                scope,
                Silent: !Flag("InteractiveInstallation"),
                Force: Flag("Force"),
                CustomArguments: Text("CustomArguments"))
            {
                RunElevated = Flag("RunAsAdministrator"),
                SkipHashCheck = Flag("SkipHashCheck"),
                PreRelease = Flag("PreRelease"),
                RemoveData = Flag("RemoveDataOnUninstall"),
                UninstallBeforeUpdate = Flag("UninstallBeforeUpdate"),
                Architecture = Text("Architecture"),
                InstallLocation = Text("CustomInstallLocation"),
                InstallParameters = Joined("CustomParameters_Install"),
                UpdateParameters = Joined("CustomParameters_Update"),
                UninstallParameters = Joined("CustomParameters_Uninstall"),
                PreInstallCommand = Text("PreInstallCommand"),
                PostInstallCommand = Text("PostInstallCommand"),
                PreUpdateCommand = Text("PreUpdateCommand"),
                PostUpdateCommand = Text("PostUpdateCommand"),
                PreUninstallCommand = Text("PreUninstallCommand"),
                PostUninstallCommand = Text("PostUninstallCommand"),
                AbortOnPreInstallFail = FlagOr("AbortOnPreInstallFail"),
                AbortOnPreUpdateFail = FlagOr("AbortOnPreUpdateFail"),
                AbortOnPreUninstallFail = FlagOr("AbortOnPreUninstallFail"),
                KillBeforeOperation = Joined("KillBeforeOperation")?.Replace(' ', ','),
            };
        }
    }
}
