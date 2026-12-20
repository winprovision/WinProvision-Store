using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using WinProvision.Providers.Provisioning.Profile;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>Carrega só a imagem em exibição e a posiciona conforme o ajuste, como o Windows numa tela de 1920 px.</summary>
public sealed partial class DesktopPreviewCanvas : UserControl
{
    private const double ScreenWidth = 1920;
    private const double CanvasWidth = 440;
    private const double CanvasHeight = 248;

    private ProvisioningViewModel? _model;
    private Bitmap? _bitmap;
    private (string? Path, bool FullSize) _loaded;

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
        };
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ProvisioningViewModel.PreviewImagePath) or nameof(ProvisioningViewModel.Fit))
            Draw();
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
            return fullSize ? new Bitmap(stream) : Bitmap.DecodeToWidth(stream, 960);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NullReferenceException)
        {
            // Arquivo que não é imagem: a prévia fica no fundo padrão.
            return null;
        }
    }
}
