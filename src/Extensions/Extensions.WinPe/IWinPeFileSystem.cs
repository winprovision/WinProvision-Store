namespace WinProvision.Extensions.WinPe;

/// <summary>Abstração mínima de disco para testar o ADK/WinPE sem depender da instalação real.</summary>
public interface IWinPeFileSystem
{
    bool FileExists(string path);
    bool DirectoryExists(string path);
    void DeleteDirectory(string path);
    void DeleteFile(string path);
}

public sealed class WindowsWinPeFileSystem : IWinPeFileSystem
{
    public bool FileExists(string path) => File.Exists(path);
    public bool DirectoryExists(string path) => Directory.Exists(path);
    public void DeleteDirectory(string path) => Directory.Delete(path, recursive: true);
    public void DeleteFile(string path) => File.Delete(path);
}
