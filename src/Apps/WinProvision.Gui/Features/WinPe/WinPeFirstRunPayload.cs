using System.IO.Compression;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Updates;
using WinProvision.Contracts.WinPe;
using WinProvision.Engine.Base.Bundles;
using WinProvision.Extensions.OfflinePackage;
using WinProvision.Gui.Features.Bundles;
using WinProvision.Gui.Features.Provisioning;
using WinProvision.Orchestration.Bundles;
using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Profile;
using WinProvision.Providers.Provisioning.Unattend;

namespace WinProvision.Gui.Features.WinPe;

/// <summary>O que a pessoa escolheu levar para o Windows novo. Campos vazios ficam de fora.</summary>
/// <param name="ExtraDirectory">Pasta extra da mídia: um instalador que já esteja nela é aproveitado.</param>
internal sealed record WinPeFirstRunOptions(
    string? InstallerPath,
    string? ExtraDirectory,
    string? ProfilePath,
    string? OfflinePackagePath,
    bool AllowUnsigned);

/// <param name="Warnings">O que ficou de fora sem impedir a mídia.</param>
internal sealed record WinPeFirstRunFiles(IReadOnlyList<WinPeBootstrapFile> Files, IReadOnlyList<string> Warnings);

/// <summary>Reúne instalador, perfil, pacote offline e scripts que vão para a pasta <c>WinProvision</c> da mídia.</summary>
internal static class WinPeFirstRunPayload
{
    private const string InstallerPattern = "WinProvision.Store-*.msi";
    private const string OfflineIndex = "offline.json";

    /// <param name="workDirectory">Pasta temporária, só desta geração, para os scripts.</param>
    public static async Task<OperationResult<WinPeFirstRunFiles>> BuildAsync(
        WinPeFirstRunOptions options,
        IAppInstallerSource? installerSource,
        string appDirectory,
        string workDirectory,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var files = new List<WinPeBootstrapFile>();
        var warnings = new List<string>();
        Directory.CreateDirectory(workDirectory);

        if (options.ProfilePath is { } profilePath)
        {
            // A coleção de pacotes também é .json, com outro formato: vira um perfil só com os programas.
            if (await ReadCollectionAsync(profilePath, cancellationToken).ConfigureAwait(false) is { } collection)
            {
                var (profile, skipped) = CollectionProfile.Create(collection);
                if (profile.Software.Packages.Count == 0)
                    return Fail(OperationErrorCode.InvalidArgument,
                        string.Format(Localizer.T("The collection '{0}' has no WinGet, Chocolatey or Microsoft Store packages."), profilePath));
                if (skipped.Count > 0)
                    warnings.Add(string.Format(
                        Localizer.T("Left out, because the first logon only installs WinGet, Chocolatey and Microsoft Store packages: {0}"),
                        string.Join(", ", skipped)));

                profilePath = Path.Combine(workDirectory, UnattendMediaBundleBuilder.ProfileFileName);
                await File.WriteAllTextAsync(profilePath, ProvisioningProfileSerializer.Serialize(profile), cancellationToken).ConfigureAwait(false);
            }

            var loaded = await new LocalProfileSource(profilePath).LoadAsync(cancellationToken).ConfigureAwait(false);
            if (loaded.Value is not { } value)
                return Fail(loaded.ErrorCode, loaded.Message ?? Localizer.T("Invalid profile."));

            files.Add(new(Path.GetFullPath(profilePath), UnattendMediaBundleBuilder.ProfileFileName));
            foreach (var item in (value.Profile.Appearance.Wallpaper?.Items ?? []).Append<ProfileFileRef?>(value.Profile.Software.Office?.ConfigurationFile))
            {
                if (item?.RelativePath is not { } relative)
                    continue;
                var asset = await value.Assets.GetFileAsync(item, cancellationToken).ConfigureAwait(false);
                if (asset.Value is not { } source)
                    return Fail(asset.ErrorCode, asset.Message ?? relative);
                files.Add(new(source, relative));
            }
        }

        if (options.OfflinePackagePath is { } package)
        {
            if (!IsOfflinePackage(package))
                return Fail(OperationErrorCode.InvalidArgument,
                    string.Format(Localizer.T("'{0}' is not an offline package exported by WinProvision."), package));
            files.Add(new(await WithoutApplicationAsync(Path.GetFullPath(package), workDirectory, cancellationToken).ConfigureAwait(false),
                WinPeFirstRun.OfflinePackageFileName));
        }

        foreach (var (name, script) in new[]
            {
                (WinPeFirstRun.SetupCompleteScript, UnattendFirstRunBuilder.BuildSetupComplete(options.AllowUnsigned)),
                (WinPeFirstRun.FirstLogonScript, UnattendFirstRunBuilder.BuildFirstLogon(options.AllowUnsigned)),
            })
        {
            var path = Path.Combine(workDirectory, name);
            await File.WriteAllBytesAsync(path, UnattendFirstRunBuilder.Encode(script), cancellationToken).ConfigureAwait(false);
            files.Add(new(path, Path.Combine(WinPeFirstRun.FolderName, name)));
        }

        // Por último: é a única etapa que pode baixar algo.
        if (options.InstallerPath is { } chosen)
        {
            if (!File.Exists(chosen) || !chosen.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
                return Fail(OperationErrorCode.PackageNotFound,
                    string.Format(Localizer.T("The WinProvision installer (.msi) was not found at '{0}'."), chosen));
            files.Add(Installer(Path.GetFullPath(chosen)));
        }
        else if (FindInstaller(options.ExtraDirectory) is null)
        {
            var installer = FindInstaller(appDirectory);
            if (installer is null)
            {
                var downloaded = installerSource is null ? null : await installerSource.GetAsync(progress, cancellationToken).ConfigureAwait(false);
                if (downloaded?.Status == OperationStatus.Cancelled)
                    cancellationToken.ThrowIfCancellationRequested();
                if (downloaded?.Value is not { } path)
                    return Fail(downloaded?.ErrorCode ?? OperationErrorCode.PackageNotFound,
                        $"{Localizer.T("Could not get the WinProvision installer. Choose the .msi file or clear the option to install WinProvision.")} {downloaded?.Message}".TrimEnd());
                installer = path;
            }

            files.Add(Installer(installer));
        }

        return OperationResults.Ok(new WinPeFirstRunFiles(files, warnings));
    }

    // O script procura o instalador pelo nome padrão; um arquivo renomeado pela pessoa também precisa servir.
    private static WinPeBootstrapFile Installer(string path)
    {
        var name = Path.GetFileName(path);
        return new(path, name.StartsWith("WinProvision.Store-", StringComparison.OrdinalIgnoreCase) ? name : "WinProvision.Store-installer.msi");
    }

    private static string? FindInstaller(string? directory) =>
        Directory.Exists(directory) ? Directory.EnumerateFiles(directory, InstallerPattern).FirstOrDefault() : null;

    private static bool IsOfflinePackage(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            return zip.GetEntry(OfflineIndex) is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return false;
        }
    }

    /// <summary>Nulo quando o arquivo não é uma coleção; quem lê o perfil relata o erro.</summary>
    private static async Task<PackageBundle?> ReadCollectionAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            return new FileInfo(path) is { Exists: true, Length: <= BundlesService.MaxBundleBytes }
                ? BundleDocuments.Parse(await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false)).Value
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // A mídia já leva o instalador do app: a cópia dentro do ZIP só ocuparia espaço.
    private static async Task<string> WithoutApplicationAsync(string package, string workDirectory, CancellationToken cancellationToken)
    {
        var copy = Path.Combine(workDirectory, WinPeFirstRun.OfflinePackageFileName);
        try
        {
            return await OfflinePackageBuilder.CopyWithoutApplicationAsync(package, copy, cancellationToken).ConfigureAwait(false) ? copy : package;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Sem espaço para a cópia, por exemplo: o ZIP original instala do mesmo jeito.
            return package;
        }
    }

    private static OperationResult<WinPeFirstRunFiles> Fail(OperationErrorCode code, string message) =>
        OperationResults.Fail<WinPeFirstRunFiles>(code, message);
}
