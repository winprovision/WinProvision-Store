using System.Diagnostics;

namespace WinProvision.Extensions.WinPe;

/// <summary>Abstração mínima de disco para permitir testes do detector sem depender do ADK real.</summary>
public interface IWinPeFileSystem
{
    bool FileExists(string path);
    string? GetFileVersion(string path);
}

public sealed class WindowsWinPeFileSystem : IWinPeFileSystem
{
    public bool FileExists(string path) => File.Exists(path);

    public string? GetFileVersion(string path)
    {
        if (!File.Exists(path))
            return null;

        var info = FileVersionInfo.GetVersionInfo(path);
        return string.IsNullOrWhiteSpace(info.FileVersion)
            ? (string.IsNullOrWhiteSpace(info.ProductVersion) ? null : info.ProductVersion.Trim())
            : info.FileVersion.Trim();
    }
}
