using WinProvision.Contracts.Operations;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>Chamadas nativas da área de trabalho. Testes usam um fake; nada aqui passa pelo registro.</summary>
public interface IDesktopShell
{
    OperationResult SetWallpaper(string imagePath);

    OperationResult SetSlideshow(string folder, WallpaperFit fit, TimeSpan interval, bool shuffle);

    /// <summary>Avisa as janelas de que o tema mudou.</summary>
    void NotifyThemeChanged();
}
