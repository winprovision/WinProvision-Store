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
        foreach (var item in section.Items)
        {
            var source = await ImageFiles.ReadAsync(item, assets, cancellationToken).ConfigureAwait(false);
            if (!source.IsSuccess)
                return OperationResult.Fail(source.ErrorCode, source.Message!);
            sources.Add(source.Value);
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

    /// <summary>Valores de <c>WallpaperStyle</c> e <c>TileWallpaper</c>.</summary>
    internal static (string Style, string Tile) FitValues(WallpaperFit fit) => fit switch
    {
        WallpaperFit.Fit => ("6", "0"),
        WallpaperFit.Stretch => ("2", "0"),
        WallpaperFit.Tile => ("0", "1"),
        WallpaperFit.Center => ("0", "0"),
        WallpaperFit.Span => ("22", "0"),
        _ => ("10", "0"),
    };

    private void SetFit(WallpaperFit fit)
    {
        var (style, tile) = FitValues(fit);
        registry.SetString(RegistryWrites.Hive, DesktopKey, "WallpaperStyle", style);
        registry.SetString(RegistryWrites.Hive, DesktopKey, "TileWallpaper", tile);
    }
}
