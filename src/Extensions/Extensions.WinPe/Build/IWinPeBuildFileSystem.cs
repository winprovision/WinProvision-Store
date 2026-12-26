using System.Security.Cryptography;
using System.Text;

namespace WinProvision.Extensions.WinPe.Build;

/// <summary>
/// Abstração de sistema de arquivos para construção do <c>boot.wim</c> e staging da mídia WinPE,
/// permitindo testes unitários completos sem I/O real.
/// </summary>
public interface IWinPeBuildFileSystem
{
    bool FileExists(string path);
    bool DirectoryExists(string path);
    bool IsDirectoryEmpty(string path);
    long GetFileLength(string path);
    void CreateDirectory(string path);
    void DeleteDirectory(string path, bool recursive);
    void DeleteFile(string path);
    IReadOnlyList<string> EnumerateFiles(string directoryPath, bool recursive = false);
    IReadOnlyList<string> EnumerateDirectories(string directoryPath);
    Task CopyFileAsync(string sourcePath, string destinationPath, bool overwrite, CancellationToken cancellationToken = default);
    void MoveFile(string sourcePath, string destinationPath, bool overwrite);
    Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken = default);
    Task WriteAllBytesAsync(string path, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default);
    Task WriteAllTextAsync(string path, string content, Encoding encoding, CancellationToken cancellationToken = default);
    Task<string> ComputeSha256HexAsync(string path, CancellationToken cancellationToken = default);
}

/// <summary>Implementação real em disco de <see cref="IWinPeBuildFileSystem"/>.</summary>
public sealed class RealWinPeBuildFileSystem : IWinPeBuildFileSystem
{
    private const int CopyBufferSize = 1 << 20;

    public static RealWinPeBuildFileSystem Instance { get; } = new();

    public bool FileExists(string path) => File.Exists(path);

    public bool DirectoryExists(string path) => Directory.Exists(path);

    public bool IsDirectoryEmpty(string path) =>
        !Directory.EnumerateFileSystemEntries(path).Any();

    public long GetFileLength(string path) => new FileInfo(path).Length;

    public void CreateDirectory(string path) => Directory.CreateDirectory(path);

    public void DeleteDirectory(string path, bool recursive) => Directory.Delete(path, recursive);

    public void DeleteFile(string path) => File.Delete(path);

    public IReadOnlyList<string> EnumerateFiles(string directoryPath, bool recursive = false) =>
        Directory.GetFiles(
            directoryPath,
            "*",
            recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly);

    public IReadOnlyList<string> EnumerateDirectories(string directoryPath) =>
        Directory.GetDirectories(directoryPath);

    public async Task CopyFileAsync(
        string sourcePath,
        string destinationPath,
        bool overwrite,
        CancellationToken cancellationToken = default)
    {
        var parent = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);

        var mode = overwrite ? FileMode.Create : FileMode.CreateNew;
        await using var source = new FileStream(
            sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var destination = new FileStream(
            destinationPath, mode, FileAccess.Write, FileShare.None, CopyBufferSize, FileOptions.Asynchronous);
        await source.CopyToAsync(destination, CopyBufferSize, cancellationToken).ConfigureAwait(false);
    }

    public void MoveFile(string sourcePath, string destinationPath, bool overwrite)
    {
        var parent = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);

        File.Move(sourcePath, destinationPath, overwrite);
    }

    public Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken = default) =>
        File.ReadAllBytesAsync(path, cancellationToken);

    public async Task WriteAllBytesAsync(
        string path,
        ReadOnlyMemory<byte> content,
        CancellationToken cancellationToken = default)
    {
        var parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);

        await File.WriteAllBytesAsync(path, content, cancellationToken).ConfigureAwait(false);
    }

    public async Task WriteAllTextAsync(
        string path,
        string content,
        Encoding encoding,
        CancellationToken cancellationToken = default)
    {
        var parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);

        await File.WriteAllTextAsync(path, content, encoding, cancellationToken).ConfigureAwait(false);
    }

    public async Task<string> ComputeSha256HexAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
