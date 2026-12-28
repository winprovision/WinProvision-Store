using System.Security.Cryptography;
using System.Text;
using WinProvision.Extensions.WinPe.Agent;
using WinProvision.Extensions.WinPe.Build;

namespace Extensions.WinPe.Tests;

/// <summary>Sistema de arquivos totalmente em memória para testar o construtor do <c>boot.wim</c> e o stager sem I/O real.</summary>
internal sealed class FakeBuildFileSystem : IWinPeBuildFileSystem, IWinPeConfigFileSystem
{
    public Dictionary<string, byte[]> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, long> FileLengthOverrides { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Directories { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> ReparsePoints { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> DirectoryLinks { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Action<string, string>? OnAfterCopy { get; set; }

    public void AddDirectoryReparsePoint(string linkPath, string targetDirectoryPath)
    {
        var link = NormalizeDir(linkPath);
        var target = NormalizeDir(targetDirectoryPath);
        CreateDirectory(link);
        CreateDirectory(target);
        ReparsePoints.Add(link);
        DirectoryLinks[link] = target;
    }

    public void AddFileReparsePoint(string linkPath, byte[]? content = null)
    {
        var full = Path.GetFullPath(linkPath);
        AddFile(full, content ?? [1]);
        ReparsePoints.Add(full);
    }

    public void AddFile(string path, byte[] content)
    {
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir))
            CreateDirectory(dir);
        Files[full] = content;
    }

    public void AddTextFile(string path, string content) =>
        AddFile(path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content));

    public bool FileExists(string path) => Files.ContainsKey(Path.GetFullPath(path));

    public bool DirectoryExists(string path) => Directories.Contains(NormalizeDir(path));

    public bool IsReparsePoint(string path) => ReparsePoints.Contains(NormalizeDir(path));

    public bool IsDirectoryEmpty(string path)
    {
        var prefix = NormalizeDir(path) + Path.DirectorySeparatorChar;
        return !Files.Keys.Any(f => f.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            && !Directories.Any(d => d.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    public long GetFileLength(string path)
    {
        var full = Path.GetFullPath(path);
        return FileLengthOverrides.TryGetValue(full, out var overridden) ? overridden : Files[full].Length;
    }

    public string ReadAllText(string path) =>
        Encoding.UTF8.GetString(Files[Path.GetFullPath(path)]);

    public void CreateDirectory(string path)
    {
        var current = NormalizeDir(path);
        while (!string.IsNullOrEmpty(current))
        {
            Directories.Add(current);
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                break;
            current = NormalizeDir(parent);
        }
    }

    public void DeleteDirectory(string path, bool recursive)
    {
        var target = NormalizeDir(path);
        if (ReparsePoints.Contains(target))
        {
            // Apaga apenas o link/junção, sem tocar no diretório alvo nem nos arquivos do alvo.
            ReparsePoints.Remove(target);
            DirectoryLinks.Remove(target);
            Directories.Remove(target);
            return;
        }

        var prefix = target + Path.DirectorySeparatorChar;
        if (recursive)
        {
            foreach (var f in Files.Keys.Where(f => f.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
                Files.Remove(f);
            foreach (var d in Directories.Where(d => d.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
            {
                ReparsePoints.Remove(d);
                DirectoryLinks.Remove(d);
                Directories.Remove(d);
            }
        }

        Directories.Remove(target);
    }

    public void DeleteFile(string path) => Files.Remove(Path.GetFullPath(path));

    public IReadOnlyList<string> EnumerateFiles(string directoryPath, bool recursive = false)
    {
        var dir = NormalizeDir(directoryPath);
        var prefix = dir + Path.DirectorySeparatorChar;
        return Files.Keys
            .Where(f =>
            {
                if (!f.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return false;
                if (recursive)
                    return true;
                var rest = f[prefix.Length..];
                return !rest.Contains(Path.DirectorySeparatorChar);
            })
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<string> EnumerateDirectories(string directoryPath)
    {
        var dir = NormalizeDir(directoryPath);
        var prefix = dir + Path.DirectorySeparatorChar;
        return Directories
            .Where(d =>
            {
                if (!d.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return false;
                var rest = d[prefix.Length..];
                return !rest.Contains(Path.DirectorySeparatorChar);
            })
            .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public Task CopyFileAsync(string sourcePath, string destinationPath, bool overwrite, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var src = Path.GetFullPath(sourcePath);
        var dst = Path.GetFullPath(destinationPath);
        if (!Files.TryGetValue(src, out var data))
            throw new FileNotFoundException($"Arquivo inexistente: '{src}'.", src);
        if (!overwrite && Files.ContainsKey(dst))
            throw new IOException($"Arquivo já existe: '{dst}'.");
        AddFile(dst, data.ToArray());
        if (FileLengthOverrides.TryGetValue(src, out var overridden))
            FileLengthOverrides[dst] = overridden;
        OnAfterCopy?.Invoke(src, dst);
        return Task.CompletedTask;
    }

    public void MoveFile(string sourcePath, string destinationPath, bool overwrite)
    {
        var src = Path.GetFullPath(sourcePath);
        var dst = Path.GetFullPath(destinationPath);
        if (!Files.TryGetValue(src, out var data))
            throw new FileNotFoundException($"Arquivo inexistente: '{src}'.", src);
        if (!overwrite && Files.ContainsKey(dst))
            throw new IOException($"Arquivo já existe: '{dst}'.");
        AddFile(dst, data);
        Files.Remove(src);
    }

    public Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var full = Path.GetFullPath(path);
        return Task.FromResult(Files[full].ToArray());
    }

    public Task WriteAllBytesAsync(string path, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        AddFile(path, content.ToArray());
        return Task.CompletedTask;
    }

    public Task WriteAllTextAsync(string path, string content, Encoding encoding, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        AddFile(path, encoding.GetBytes(content));
        return Task.CompletedTask;
    }

    public Task<string> ComputeSha256HexAsync(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var full = Path.GetFullPath(path);
        var hash = SHA256.HashData(Files[full]);
        return Task.FromResult(Convert.ToHexString(hash).ToLowerInvariant());
    }

    private static string NormalizeDir(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
}
