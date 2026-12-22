using WinProvision.Contracts.Operations;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>Chamadas nativas da área de trabalho. Testes usam um fake; nada aqui passa pelo registro.</summary>
public interface IDesktopShell
{
    OperationResult SetWallpaper(string imagePath);

    OperationResult SetSlideshow(string folder, WallpaperFit fit, TimeSpan interval, bool shuffle);

    /// <summary>Avisa as janelas de que o tema mudou.</summary>
    void NotifyThemeChanged();

    /// <summary>Avisa a barra de tarefas de que as preferências mudaram.</summary>
    void NotifyTaskbarChanged();

    /// <summary>Ocultar automaticamente, pela API de barra de aplicativos (sem editar o registro).</summary>
    OperationResult SetTaskbarAutoHide(bool autoHide);

    /// <summary>Notificação suave de atualização do Shell (ícones, Explorador, barra de tarefas e políticas) sem reiniciar o processo.</summary>
    void RefreshExplorer() { }
}
