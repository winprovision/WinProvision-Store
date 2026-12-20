using System.Security.Cryptography;
using System.Text;
using WinProvision.Contracts.Operations;
using WinProvision.Core.Storage;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>
/// Copia as imagens para uma pasta estável (o pendrive pode sair) e aplica imagem única ou apresentação.
/// Os nomes incluem o hash do conteúdo: reaplicar não sobrescreve um arquivo em uso.
/// </summary>
public sealed class WallpaperApplier(IRegistryService registry, IDesktopShell desktop, string? targetDirectory = null)
{
    public const string DesktopKey = @"Control Panel\Desktop";
    public const string BackgroundKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Wallpapers";
    private const long MaxImageBytes = 50 * 1024 * 1024;

    public static string DefaultDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinProvision", "Wallpapers");

    private readonly string _root = targetDirectory ?? DefaultDirectory;

    public async Task<OperationResult> ApplyAsync(WallpaperSection section, IProfileAssets assets, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(section);
        ArgumentNullException.ThrowIfNull(assets);
        if (section.Mode == WallpaperMode.None)
            return OperationResult.Ok();

        var sources = new List<(string Path, string Hash, string Name)>();
        try
        {
            foreach (var item in section.Items)
            {
                var file = await assets.GetFileAsync(item, cancellationToken).ConfigureAwait(false);
                if (!file.IsSuccess || file.Value is null)
                    return OperationResult.Fail(file.ErrorCode, file.Message!);

                var name = ProvisioningProfileValidator.TargetName(item);
                if (new FileInfo(file.Value).Length > MaxImageBytes)
                    return OperationResult.Fail(OperationErrorCode.InvalidArgument, $"imagem '{name}' grande demais.");

                string hash;
                await using (var stream = File.OpenRead(file.Value))
                    hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
                if (item.Sha256 is { } expected && !expected.Equals(hash, StringComparison.OrdinalIgnoreCase))
                    return OperationResult.Fail(OperationErrorCode.HashMismatch, $"imagem '{name}' não confere com o sha256 do perfil.");

                sources.Add((file.Value, hash, name));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return OperationResult.Fail(OperationErrorCode.Unknown, $"não foi possível ler as imagens: {ex.Message}");
        }

        return RegistryWrites.Guard("Papel de parede", () => section.Mode == WallpaperMode.Single
            ? ApplySingle(section, sources[0])
            : ApplySlideshow(section, sources));
    }

    private OperationResult ApplySingle(WallpaperSection section, (string Path, string Hash, string Name) source)
    {
        var target = Copy(source.Path, _root, $"{source.Hash[..12]}_{source.Name}");
        SetFit(section.Fit);
        registry.SetDWord(RegistryWrites.Hive, BackgroundKey, "BackgroundType", 0);
        return desktop.SetWallpaper(target);
    }

    private OperationResult ApplySlideshow(WallpaperSection section, List<(string Path, string Hash, string Name)> sources)
    {
        // Uma pasta por conjunto: a apresentação mostra exatamente as imagens deste perfil.
        var set = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|', sources.Select(s => s.Hash + s.Name)))));
        var folder = Path.Combine(_root, "Slideshow", set[..12]);
        for (var i = 0; i < sources.Count; i++)
            Copy(sources[i].Path, folder, $"{i:D3}_{sources[i].Name}");

        SetFit(section.Fit);
        registry.SetDWord(RegistryWrites.Hive, BackgroundKey, "BackgroundType", 2);
        return desktop.SetSlideshow(folder, section.Fit, TimeSpan.FromMinutes(section.SlideshowIntervalMinutes), section.Shuffle);
    }

    private static string Copy(string source, string folder, string name)
    {
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, name);
        if (!File.Exists(target))
        {
            var partial = target + ".partial";
            File.Copy(source, partial, overwrite: true);
            File.Move(partial, target, overwrite: true);
        }

        return target;
    }

    private void SetFit(WallpaperFit fit)
    {
        var (style, tile) = fit switch
        {
            WallpaperFit.Fit => ("6", "0"),
            WallpaperFit.Stretch => ("2", "0"),
            WallpaperFit.Tile => ("0", "1"),
            WallpaperFit.Center => ("0", "0"),
            WallpaperFit.Span => ("22", "0"),
            _ => ("10", "0"),
        };
        registry.SetString(RegistryWrites.Hive, DesktopKey, "WallpaperStyle", style);
        registry.SetString(RegistryWrites.Hive, DesktopKey, "TileWallpaper", tile);
    }
}
