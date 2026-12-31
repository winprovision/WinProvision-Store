using WinProvision.Contracts.Operations;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>Um perfil local pronto para viajar: o arquivo e as imagens que ele cita, relativas à pasta dele.</summary>
public sealed record PortableProfile(string ProfilePath, ProvisioningProfile Profile, IReadOnlyList<string> Images);

/// <summary>Leva o <c>profile.json</c> e as imagens dele para outra pasta (a <c>WinProvision\App\</c>).</summary>
public static class ProfileFolder
{
    /// <summary>
    /// Lê um arquivo <c>.json</c> ou uma pasta com <c>profile.json</c>. Recusa a imagem que não vai junto: a que só
    /// existe no GitHub e a que não está no disco.
    /// </summary>
    public static Task<OperationResult<PortableProfile>> ReadAsync(string path, CancellationToken cancellationToken = default) =>
        ReadAsync(path, skipMissing: false, cancellationToken);

    /// <summary>Como <see cref="ReadAsync(string, CancellationToken)"/>, mas deixa de fora só a imagem que não pode ir.</summary>
    public static Task<OperationResult<PortableProfile>> ReadAvailableAsync(string path, CancellationToken cancellationToken = default) =>
        ReadAsync(path, skipMissing: true, cancellationToken);

    private static async Task<OperationResult<PortableProfile>> ReadAsync(string path, bool skipMissing, CancellationToken cancellationToken)
    {
        var loaded = await new LocalProfileSource(path).LoadAsync(cancellationToken).ConfigureAwait(false);
        if (!loaded.IsSuccess || loaded.Value is not { } value)
            return OperationResults.Fail<PortableProfile>(loaded.ErrorCode, loaded.Message ?? "perfil inválido.");

        var images = new List<string>();
        foreach (var item in Items(value.Profile))
        {
            var file = await value.Assets.GetFileAsync(item, cancellationToken).ConfigureAwait(false);
            if (!file.IsSuccess && skipMissing)
                continue;
            if (!file.IsSuccess)
                return OperationResults.Fail<PortableProfile>(file.ErrorCode, $"o perfil cita uma imagem que não pode ir junto: {file.Message}");
            images.Add(item.RelativePath!);
        }

        var full = Path.GetFullPath(Directory.Exists(path) ? Path.Combine(path, LocalProfileSource.FileName) : path);
        return OperationResults.Ok(new PortableProfile(full, value.Profile,
            [.. images.Distinct(StringComparer.OrdinalIgnoreCase)]));
    }

    /// <summary>Grava <c>profile.json</c> e as imagens em <paramref name="destination"/>. Lança <see cref="IOException"/>.</summary>
    public static void Copy(PortableProfile profile, string destination)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var folder = Path.GetDirectoryName(profile.ProfilePath)!;
        Directory.CreateDirectory(destination);
        CopyFile(profile.ProfilePath, Path.Combine(destination, LocalProfileSource.FileName));
        foreach (var relative in profile.Images)
            CopyFile(Path.GetFullPath(relative, folder), Path.GetFullPath(relative, destination));
    }

    private static IEnumerable<WallpaperItem> Items(ProvisioningProfile profile)
    {
        if (profile.Appearance.Wallpaper is { Mode: not WallpaperMode.None } wallpaper)
        {
            foreach (var item in wallpaper.Items)
                yield return item;
        }

        if (profile.Appearance.LockScreen?.Image is { } image)
            yield return image;
    }

    private static void CopyFile(string source, string destination)
    {
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            return;

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Copy(source, destination, overwrite: true);
        // Vindo de um DVD, o arquivo chega somente leitura e travaria a limpeza da pasta.
        File.SetAttributes(destination, FileAttributes.Normal);
    }
}
