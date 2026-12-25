// Adaptado de UniGetUI.PackageEngine.Managers.Generic.InstallerFeeds.FeedIndexCommand e WinInstaller.WinInstallerIndexer — Copyright (c) 2025 Martí Climent — MIT License.
// Origem: https://github.com/Devolutions/UniGetUI. Ver THIRD-PARTY-NOTICES.md (BLOCO-429).
using System.Text.Json;
using WinProvision.Core.Diagnostics;
using WinProvision.Core.Tools;
using WinProvision.Providers.InstallerPackages.Interop;

namespace WinProvision.Providers.InstallerPackages.Catalog;

public sealed record FeedIndexReport(string IndexPath, IReadOnlyList<FeedIndexEntry> Packages, IReadOnlyList<FeedProblem> Skipped);

/// <summary>
/// <c>winprovision pkg-index &lt;pasta&gt;</c>: grava o <c>index.json</c> que publica uma pasta de instaladores como feed web, com
/// identificador, versão e SHA-256 lidos dos próprios arquivos.
/// </summary>
public static class FeedIndexWriter
{
    public static async Task<FeedIndexReport> WriteAsync(string folder, CancellationToken cancellationToken = default)
    {
        folder = Path.GetFullPath(folder);
        var entries = new List<FeedIndexEntry>();
        var skipped = new List<FeedProblem>();
        foreach (var file in FeedReader.EnumeratePackages(folder))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var metadata = InstallerFile.Read(file);
                // O índice web só publica o que instala em silêncio.
                if (metadata.Details.InstallArguments is null)
                {
                    skipped.Add(new FeedProblem(Path.GetRelativePath(folder, file),
                        $"Não há parâmetros silenciosos conhecidos para este {InstallerKinds.Describe(metadata.Details.Kind)}. "
                        + $"Escreva-os como \"installArguments\" em {Path.GetFileName(InstallerFile.ManifestPath(file))}."));
                    continue;
                }

                entries.Add(new FeedIndexEntry
                {
                    Id = metadata.Id,
                    Name = metadata.Name,
                    Version = metadata.Version,
                    File = FeedLocation.RelativeUrlPath(folder, file),
                    Sha256 = await FileHashing.Sha256FileAsync(file, cancellationToken).ConfigureAwait(false),
                    Size = new FileInfo(file).Length,
                    Architectures = metadata.Architectures.Count > 0 ? [.. metadata.Architectures] : null,
                    Windows = metadata.Details.ToIndex(),
                });
            }
            catch (Exception ex) when (FeedReader.IsUnreadable(ex))
            {
                skipped.Add(new FeedProblem(Path.GetRelativePath(folder, file), ex.Message));
            }
        }

        entries.Sort((a, b) => string.CompareOrdinal(a.File, b.File));
        var destination = Path.Combine(folder, FeedLocation.IndexFileName);
        var index = new FeedIndex
        {
            Version = FeedIndex.CurrentVersion,
            Packages = ExistingMacPackages(destination),
            WindowsPackages = [.. entries],
        };
        var temporary = destination + ".tmp";
        await File.WriteAllBytesAsync(temporary, JsonSerializer.SerializeToUtf8Bytes(index, FeedIndexJsonContext.Default.FeedIndex), cancellationToken).ConfigureAwait(false);
        File.Move(temporary, destination, overwrite: true);
        return new FeedIndexReport(destination, entries, skipped);
    }

    // O mesmo índice pode servir Macs com UniGetUI: a parte deles não é apagada.
    private static JsonElement[] ExistingMacPackages(string path)
    {
        try
        {
            return File.Exists(path)
                && JsonSerializer.Deserialize(File.ReadAllBytes(path), FeedIndexJsonContext.Default.FeedIndex) is { Version: FeedIndex.CurrentVersion } index
                ? index.Packages
                : [];
        }
        catch (JsonException ex)
        {
            AppLog.Warn($"O índice {path} não pôde ser lido e será refeito: {ex.Message}");
            return [];
        }
    }
}
