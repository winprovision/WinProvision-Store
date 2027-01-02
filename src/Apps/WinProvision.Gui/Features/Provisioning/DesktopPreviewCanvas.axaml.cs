using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using WinProvision.Providers.Provisioning.Profile;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>
/// Carrega só o papel de parede em exibição e o posiciona conforme o ajuste, como o Windows numa tela de 1920 px.
/// Os ícones da barra de tarefas vêm do <see cref="CanvasAssetCache"/>; sem eles fica o desenho vetorial.
/// </summary>
public sealed partial class DesktopPreviewCanvas : UserControl
{
    private const double ScreenWidth = 1920;
    private const double CanvasWidth = 596;
    private const double CanvasHeight = 335;

    private ProvisioningViewModel? _model;
    private Bitmap? _bitmap;
    private (string? Path, bool FullSize) _loaded;
    private string? _bar;
    private bool _loadingTaskbar;

    public DesktopPreviewCanvas()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_model is not null)
                _model.PropertyChanged -= OnModelChanged;
            _model = DataContext as ProvisioningViewModel;
            if (_model is not null)
                _model.PropertyChanged += OnModelChanged;
            Draw();
            _ = ShowTaskbarAsync();
        };
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ProvisioningViewModel.PreviewImagePath) or nameof(ProvisioningViewModel.Fit))
            Draw();
        // A troca de perfil ou de tema passa por aqui; também é a nova tentativa depois de uma falha de rede.
        else if (e.PropertyName is nameof(ProvisioningViewModel.TaskbarColor) or nameof(ProvisioningViewModel.IsWindows10Target))
            _ = ShowTaskbarAsync();
    }

    private async Task ShowTaskbarAsync()
    {
        if (_model is null)
            return;

        var windows10 = _model.IsWindows10Target;
        Taskbar.Height = windows10 ? 15 : 19;
        var theme = _model.IsSystemLight ? "light" : "dark";
        var bar = windows10 ? $"10-{theme}" : theme;
        if (bar == _bar && (_loadingTaskbar || (windows10 ? AssetBar10 : AssetBar).IsVisible))
            return;

        _bar = bar;
        _loadingTaskbar = true;
        UseAssets(false, windows10);

        Control[] panels = windows10 ? [AssetBar10] : [AssetBar, AssetTray];
        var images = panels.SelectMany(panel => panel.GetLogicalDescendants()).OfType<Image>().ToArray();
        var bitmaps = await Task.WhenAll(images.Select(image =>
            CanvasAssetCache.Shared.GetAsync(((string)image.Tag!).Replace("{0}", theme, StringComparison.Ordinal))));

        // O tema ou o Windows alvo mudou durante o download: a chamada mais nova cuida da barra.
        if (bar != _bar)
            return;
        _loadingTaskbar = false;
        if (bitmaps.Any(bitmap => bitmap is null))
            return;

        for (var i = 0; i < images.Length; i++)
            images[i].Source = bitmaps[i];
        UseAssets(true, windows10);
    }

    private void UseAssets(bool on, bool windows10)
    {
        AssetBar.IsVisible = AssetTray.IsVisible = on && !windows10;
        AssetBar10.IsVisible = on && windows10;
        VectorApps.IsVisible = VectorTray.IsVisible = VectorWidgets.IsVisible = !on;
        // A bandeja do Windows 10 vem junto com a barra dele.
        TrayArea.IsVisible = !(on && windows10);
    }

    private void Draw()
    {
        var path = _model?.PreviewImagePath;
        // Centralizar e lado a lado dependem do tamanho real; os demais ajustes aceitam uma versão reduzida.
        var fullSize = _model?.Fit is WallpaperFit.Center or WallpaperFit.Tile;
        if (_loaded != (path, fullSize))
        {
            Wallpaper.Background = null;
            _bitmap?.Dispose();
            _bitmap = Load(path, fullSize);
            _loaded = (path, fullSize);
        }

        if (_bitmap is null || _model is null)
        {
            Wallpaper.Background = null;
            return;
        }

        var brush = new ImageBrush(_bitmap)
        {
            Stretch = _model.Fit switch
            {
                WallpaperFit.Fit => Stretch.Uniform,
                WallpaperFit.Stretch or WallpaperFit.Center or WallpaperFit.Tile => Stretch.Fill,
                _ => Stretch.UniformToFill,
            },
        };
        if (fullSize)
        {
            var scale = CanvasWidth / ScreenWidth;
            var size = new Size(_bitmap.PixelSize.Width * scale, _bitmap.PixelSize.Height * scale);
            var tile = _model.Fit == WallpaperFit.Tile;
            var origin = tile ? default : new Point((CanvasWidth - size.Width) / 2, (CanvasHeight - size.Height) / 2);
            brush.DestinationRect = new RelativeRect(origin, size, RelativeUnit.Absolute);
            brush.TileMode = tile ? TileMode.Tile : TileMode.None;
        }

        Wallpaper.Background = brush;
    }

    private static Bitmap? Load(string? path, bool fullSize)
    {
        if (path is null)
            return null;
        try
        {
            using var stream = File.OpenRead(path);
            return Bitmap.DecodeToWidth(stream, fullSize ? 1280 : 960);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NullReferenceException)
        {
            // Arquivo que não é imagem: a prévia fica no fundo padrão.
            return null;
        }
    }
}
