namespace WinProvision.Extensions.WinPe;

/// <summary>Abstração mínima de disco para testar presença dos arquivos do ADK/WinPE sem depender da instalação real.</summary>
public interface IWinPeFileSystem
{
    bool FileExists(string path);
}

public sealed class WindowsWinPeFileSystem : IWinPeFileSystem
{
    public bool FileExists(string path) => File.Exists(path);
}
