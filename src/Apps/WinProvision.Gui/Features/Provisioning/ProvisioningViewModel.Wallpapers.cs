using System.Globalization;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Profile;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>Um papel de parede OEM na galeria; a miniatura chega depois.</summary>
public sealed partial class OemWallpaperTile(OemWallpaper wallpaper, string name) : ObservableObject
{
    public OemWallpaper Wallpaper { get; } = wallpaper;

    public string Name { get; } = name;

    public IAsyncRelayCommand? Select { get; init; }

    [ObservableProperty] private Bitmap? _thumbnail;

    [ObservableProperty] private bool _isSelected;
}

public sealed partial class ProvisioningViewModel
{
    private readonly OemWallpaperCache? _wallpapers;
    private IReadOnlyList<OemWallpaperTile>? _gallery;
    private int _oemRequest;

    public IReadOnlyList<OemWallpaperTile> Gallery
    {
        get
        {
            if (_gallery is null)
            {
                _gallery = CreateGallery();
                MarkSelectedWallpaper();
            }

            return _gallery;
        }
    }

    private IReadOnlyList<OemWallpaperTile> CreateGallery() => _wallpapers is null
        ? []
        : [.. OemWallpaperCatalog.For(IsWindows10Target).Select(wallpaper => new OemWallpaperTile(wallpaper, NameOf(wallpaper))
        {
            Select = new AsyncRelayCommand(() => SelectOemWallpaperAsync(wallpaper)),
        })];

    public bool HasGallery => _wallpapers is not null;

    /// <summary>A troca de papel de parede e o download das miniaturas disparados pela última mudança do seletor.</summary>
    public Task PendingWallpaperSwap { get; private set; } = Task.CompletedTask;

    /// <summary>A galeria segue o Windows do seletor do topo, e a imagem do outro Windows dá lugar à padrão.</summary>
    partial void OnIsWindows10TargetChanged(bool value)
    {
        PendingWallpaperSwap = UseDefaultWallpaperAsync(value);
        if (_gallery is null)
            return;
        _gallery = null;
        OnPropertyChanged(nameof(Gallery));
        PendingWallpaperSwap = Task.WhenAll(PendingWallpaperSwap, LoadWallpaperGalleryAsync());
    }

    /// <summary>Baixa o que falta, poucos por vez; sem rede os espaços ficam vazios até a próxima visita.</summary>
    public async Task LoadWallpaperGalleryAsync()
    {
        if (_wallpapers is null)
            return;
        using var slots = new SemaphoreSlim(3);
        await Task.WhenAll(Gallery.Where(tile => tile.Thumbnail is null).Select(async tile =>
        {
            await slots.WaitAsync();
            try
            {
                var file = await _wallpapers.GetFileAsync(tile.Wallpaper);
                if (file.IsSuccess)
                    tile.Thumbnail = await Task.Run(() => (Bitmap?)ThumbnailConverter.Instance.Convert(
                        file.Value, typeof(Bitmap), null, CultureInfo.InvariantCulture));
            }
            finally
            {
                slots.Release();
            }
        }));
    }

    /// <summary>Baixa (ou usa o cache), guarda a cópia por hash junto dos perfis e usa no perfil atual.</summary>
    public async Task SelectOemWallpaperAsync(OemWallpaper wallpaper)
    {
        if (_wallpapers is null || IsBusy)
            return;

        var request = ++_oemRequest;
        StatusMessage = Localizer.T("Downloading wallpaper...");
        var file = await _wallpapers.GetFileAsync(wallpaper);
        // Outra escolha ou outro perfil chegou durante o download: este clique não vale mais.
        if (request != _oemRequest)
            return;

        var stored = file.IsSuccess
            ? await OemWallpaperCache.StoreAsync(wallpaper, file.Value!, _library.Directory)
            : null;
        if (request != _oemRequest)
            return;
        if (stored is not { IsSuccess: true })
        {
            StatusMessage = Localizer.T("Could not get this wallpaper. Check your connection and try again.");
            return;
        }

        StatusMessage = "";
        var item = stored.Value!;
        var index = _images.FindIndex(image => image.RelativePath == item.RelativePath);
        // Salvar o perfil é o que avisa a sincronização.
        if (index < 0)
        {
            AddImage(item);
        }
        else
        {
            _slide = index;
            SaveWallpaper();
        }
    }

    // Só as imagens da galeria do outro Windows saem; a imagem própria do usuário fica.
    private async Task UseDefaultWallpaperAsync(bool windows10)
    {
        var other = OemWallpaperCatalog.For(!windows10).Select(wallpaper => wallpaper.FileName).ToHashSet(StringComparer.Ordinal);
        bool FromOther(WallpaperItem item) =>
            item.RelativePath?.StartsWith(OemWallpaperCache.StoreFolder + "/", StringComparison.Ordinal) == true
            && item.FileName is { } name && other.Contains(name);

        if (_wallpapers is null || !_images.Any(FromOther))
            return;

        var request = ++_oemRequest;
        var wallpaper = OemWallpaperCatalog.Default(windows10);
        var file = await _wallpapers.GetFileAsync(wallpaper);
        var stored = file.IsSuccess && request == _oemRequest
            ? await OemWallpaperCache.StoreAsync(wallpaper, file.Value!, _library.Directory)
            : null;
        // Outra escolha, outro perfil ou outro Windows chegou no meio: esta troca não vale mais.
        if (request != _oemRequest)
            return;
        if (stored is not { IsSuccess: true })
        {
            StatusMessage = Localizer.T("Could not get this wallpaper. Check your connection and try again.");
            return;
        }

        var shown = FromOther(_images[_slide]) ? stored.Value! : _images[_slide];
        _images = [.. _images.Select(item => FromOther(item) ? stored.Value! : item).DistinctBy(item => item.RelativePath ?? item.RemoteRef)];
        _slide = Math.Max(0, _images.FindIndex(item => item.RelativePath == shown.RelativePath && item.RemoteRef == shown.RemoteRef));
        SaveWallpaper();
    }

    private void MarkSelectedWallpaper()
    {
        var current = _images.Count == 0 ? null : _images[_slide];
        var oem = current?.RelativePath?.StartsWith(OemWallpaperCache.StoreFolder + "/", StringComparison.Ordinal) == true;
        foreach (var tile in _gallery ?? [])
            tile.IsSelected = oem && current!.FileName == tile.Wallpaper.FileName;
    }

    private static string NameOf(OemWallpaper wallpaper) => wallpaper.Series switch
    {
        OemWallpaperSeries.Light => Localizer.T("Windows light"),
        OemWallpaperSeries.Dark => Localizer.T("Windows dark"),
        OemWallpaperSeries.Glow => string.Format(Localizer.T("Glow {0}"), wallpaper.Number),
        OemWallpaperSeries.Motion => string.Format(Localizer.T("Motion {0}"), wallpaper.Number),
        OemWallpaperSeries.SMode => "Windows 10 S",
        OemWallpaperSeries.Cloud => "Windows 365",
        OemWallpaperSeries.Flowers => string.Format(Localizer.T("Flower {0}"), wallpaper.Number),
        OemWallpaperSeries.Landscape => string.Format(Localizer.T("Landscape {0}"), wallpaper.Number),
        _ => string.Format(Localizer.T("Flow {0}"), wallpaper.Number),
    };
}
