using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using WinProvision.Contracts.Operations;
using WinProvision.Core.Tools;

namespace WinProvision.Extensions.OfflinePackage;

/// <param name="Version">Versão pedida pela coleção; o download traz sempre a mais recente.</param>
public sealed record OfflineRequest(string ProviderId, string PackageId, string Name, string? Version = null);

/// <summary>Um pacote que entrou no ZIP. <paramref name="Note"/> avisa o que o usuário precisa saber.</summary>
public sealed record OfflineItem(string ProviderId, string PackageId, string Name, string Version, string File,
    IReadOnlyList<string> Dependencies, string? Note = null);

public sealed record OfflineSkipped(string ProviderId, string PackageId, string Name, string Reason);

/// <summary>
/// O que entrou e o que ficou de fora. Sem itens, nenhum ZIP é gravado. <paramref name="Standalone"/>: o ZIP leva o
/// <c>Instalar.cmd</c> e instala num computador sem o aplicativo.
/// </summary>
public sealed record OfflineBuildReport(string? ZipPath, IReadOnlyList<OfflineItem> Items, IReadOnlyList<OfflineSkipped> Skipped, bool Standalone = false);

/// <summary>Baixa o instalador e o seu manifesto (<c>.yaml</c> do WinGet ou <c>.json</c>) na pasta dada.</summary>
public delegate Task<OperationResult> OfflineDownload(OfflineRequest request, string directory, CancellationToken cancellationToken);

/// <summary>Monta o ZIP offline: instaladores, um <c>.json</c> por instalador e o índice <c>offline.json</c> (BLOCO-464).</summary>
/// <param name="applicationDirectory">Pasta do aplicativo, de onde saem a CLI e o elevador (BLOCO-467).</param>
public sealed class OfflinePackageBuilder(OfflineDownload download, string? applicationDirectory = null)
{
    public const string IndexFileName = "offline.json";
    public const string InstallersFolder = "instaladores";
    public const string ScriptFileName = "Instalar.cmd";
    private const string ReadmeFileName = "LEIA-ME.txt";
    private const string DependenciesFolder = "Dependencies";
    private const string ApplicationFolder = "app";
    private const string CliFileName = "winprovision.exe";

    private readonly record struct Staged(string File, string Version);

    public async Task<OfflineBuildReport> BuildAsync(IReadOnlyList<OfflineRequest> requests, string zipPath,
        IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default, Action? packaging = null)
    {
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentException.ThrowIfNullOrWhiteSpace(zipPath);
        zipPath = Path.GetFullPath(zipPath);
        var work = Directory.CreateTempSubdirectory("WinProvision-offline-").FullName;
        try
        {
            var items = new List<OfflineItem>();
            var skipped = new List<OfflineSkipped>();
            for (var i = 0; i < requests.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var request = requests[i];
                progress?.Report(new OperationProgress("offline", Message: $"Baixando {request.Name} ({i + 1} de {requests.Count})..."));
                var relative = $"{InstallersFolder}/{items.Count + 1:D4}";
                var folder = Path.Combine(work, InstallersFolder, $"{items.Count + 1:D4}");
                Directory.CreateDirectory(folder);
                var (item, reason) = await StageAsync(request, folder, relative, cancellationToken).ConfigureAwait(false);
                if (item is not null)
                {
                    items.Add(item);
                    continue;
                }

                // Um pacote recusado não deixa arquivos no ZIP.
                Directory.Delete(folder, recursive: true);
                skipped.Add(new OfflineSkipped(request.ProviderId, request.PackageId, request.Name, reason!));
            }

            // O último download cancelado não pode terminar num ZIP.
            cancellationToken.ThrowIfCancellationRequested();
            if (items.Count == 0)
                return new OfflineBuildReport(null, items, skipped);

            packaging?.Invoke();
            var standalone = await WriteIndexAsync(work, items, skipped, cancellationToken).ConfigureAwait(false);
            progress?.Report(new OperationProgress("offline", Message: "Criando o ZIP..."));
            await WriteZipAsync(work, zipPath, cancellationToken).ConfigureAwait(false);
            return new OfflineBuildReport(zipPath, items, skipped, standalone);
        }
        finally
        {
            try
            {
                Directory.Delete(work, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Sobra na pasta temporária; o Windows a limpa depois.
            }
        }
    }

    /// <summary>
    /// Copia o ZIP sem o que só serve a um computador sem o aplicativo (<c>app/</c>, <c>Instalar.cmd</c> e as instruções).
    /// Devolve falso, sem gravar nada, quando o ZIP já não leva o aplicativo.
    /// </summary>
    public static async Task<bool> CopyWithoutApplicationAsync(string zipPath, string targetPath, CancellationToken cancellationToken = default)
    {
        await using var input = File.OpenRead(zipPath);
        using var original = new ZipArchive(input, ZipArchiveMode.Read);
        if (!original.Entries.Any(entry => IsApplication(entry.FullName)))
            return false;

        await using var output = File.Create(targetPath);
        using var copy = new ZipArchive(output, ZipArchiveMode.Create);
        foreach (var entry in original.Entries.Where(entry => !IsApplication(entry.FullName)
            && !entry.FullName.Equals(ScriptFileName, StringComparison.OrdinalIgnoreCase)
            && !entry.FullName.Equals(ReadmeFileName, StringComparison.OrdinalIgnoreCase)))
        {
            await using var target = copy.CreateEntry(entry.FullName, CompressionLevel.NoCompression).Open();
            await using var source = entry.Open();
            await source.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
        }

        return true;
    }

    private static bool IsApplication(string entryName) =>
        entryName.Replace('\\', '/').StartsWith(ApplicationFolder + "/", StringComparison.OrdinalIgnoreCase);

    private async Task<(OfflineItem? Item, string? Reason)> StageAsync(OfflineRequest request, string folder, string relative,
        CancellationToken cancellationToken)
    {
        try
        {
            var downloaded = await download(request, folder, cancellationToken).ConfigureAwait(false);
            if (!downloaded.IsSuccess)
                return (null, downloaded.Message ?? "O download falhou.");

            var (main, reason) = await PrepareAsync(folder, cancellationToken).ConfigureAwait(false);
            if (main is not { } installer)
                return (null, reason);

            var dependencies = new List<string>();
            var notes = new List<string>();
            var dependencyRoot = Path.Combine(folder, DependenciesFolder);
            if (Directory.Exists(dependencyRoot))
            {
                // Cada dependência vai para uma pasta própria: o par instalador e manifesto tem o mesmo nome.
                var number = 0;
                foreach (var manifest in Directory.GetFiles(dependencyRoot, "*.yaml"))
                {
                    var own = Path.Combine(dependencyRoot, $"{++number:D2}");
                    Directory.CreateDirectory(own);
                    foreach (var file in Directory.GetFiles(dependencyRoot, Path.GetFileNameWithoutExtension(manifest) + ".*"))
                        File.Move(file, Path.Combine(own, Path.GetFileName(file)));
                    var (dependency, why) = await PrepareAsync(own, cancellationToken).ConfigureAwait(false);
                    if (dependency is { } prepared)
                    {
                        dependencies.Add($"{relative}/{DependenciesFolder}/{number:D2}/{prepared.File}");
                        continue;
                    }

                    Directory.Delete(own, recursive: true);
                    notes.Add($"Uma dependência ficou de fora: {why}");
                }

                foreach (var left in Directory.GetFiles(dependencyRoot))
                {
                    File.Delete(left);
                    notes.Add($"Uma dependência ficou de fora: {Path.GetFileName(left)} não tem manifesto.");
                }
            }

            if (request.Version is { Length: > 0 } wanted && !string.Equals(wanted, installer.Version, StringComparison.OrdinalIgnoreCase))
                notes.Add($"A coleção pede a versão {wanted}; o ZIP leva a {installer.Version}.");

            return (new OfflineItem(request.ProviderId, request.PackageId, request.Name, installer.Version,
                $"{relative}/{installer.File}", dependencies, notes.Count > 0 ? string.Join(' ', notes) : null), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return (null, ex.Message);
        }
    }

    // Deixa na pasta só o instalador e o .json dele.
    private static async Task<(Staged? Installer, string? Reason)> PrepareAsync(string folder, CancellationToken cancellationToken)
    {
        var files = Directory.GetFiles(folder);
        var manifests = files.Where(f => Path.GetExtension(f).ToLowerInvariant() is ".yaml" or ".yml" or ".json").ToArray();
        var installers = files.Except(manifests).ToArray();
        if (installers.Length != 1 || manifests.Length != 1)
            return (null, "O download não trouxe um instalador e um manifesto.");

        var installer = installers[0];
        var manifest = manifests[0];
        var sidecar = Path.ChangeExtension(installer, ".json");
        if (!Path.GetExtension(manifest).Equals(".json", StringComparison.OrdinalIgnoreCase))
        {
            var sha = await FileHashing.Sha256FileAsync(installer, cancellationToken).ConfigureAwait(false);
            var converted = WinGetSidecar.Convert(await File.ReadAllTextAsync(manifest, cancellationToken).ConfigureAwait(false),
                Path.GetFileName(installer), sha);
            if (converted.Value is null)
                return (null, converted.Message);

            File.Delete(manifest);
            await File.WriteAllTextAsync(sidecar, converted.Value, cancellationToken).ConfigureAwait(false);
        }
        else if (!string.Equals(manifest, sidecar, StringComparison.OrdinalIgnoreCase))
        {
            File.Move(manifest, sidecar);
        }

        using var document = JsonDocument.Parse(await File.ReadAllBytesAsync(sidecar, cancellationToken).ConfigureAwait(false));
        var version = document.RootElement.TryGetProperty("version", out var value) ? value.GetString() : null;
        return (new Staged(Path.GetFileName(installer), version ?? ""), null);
    }

    // Só a CLI compilada em código nativo roda num Windows sem o .NET; a de compilação comum tem um runtimeconfig ao lado.
    private bool CopyApplication(string work)
    {
        if (applicationDirectory is null)
            return false;
        var cli = Path.Combine(applicationDirectory, CliFileName);
        var elevator = Path.Combine(applicationDirectory, "Tools", "gsudo");
        if (!File.Exists(cli) || !Directory.Exists(elevator) || File.Exists(Path.ChangeExtension(cli, ".runtimeconfig.json")))
            return false;

        var target = Path.Combine(work, ApplicationFolder);
        Directory.CreateDirectory(target);
        File.Copy(cli, Path.Combine(target, CliFileName));
        foreach (var file in Directory.GetFiles(elevator, "*", SearchOption.AllDirectories))
        {
            var copy = Path.Combine(target, "Tools", "gsudo", Path.GetRelativePath(elevator, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }

        // Os argumentos do .cmd passam adiante (--yes, --allow-unsigned).
        File.WriteAllText(Path.Combine(work, ScriptFileName),
            "@echo off\r\nchcp 65001 >nul\r\n\"%~dp0app\\winprovision.exe\" offline install \"%~dp0.\" %*\r\necho.\r\nif \"%~1\"==\"\" pause\r\n", new UTF8Encoding(false));
        return true;
    }

    private async Task<bool> WriteIndexAsync(string work, List<OfflineItem> items, List<OfflineSkipped> skipped, CancellationToken cancellationToken)
    {
        var files = new List<OfflineFile>();
        foreach (var path in Directory.GetFiles(work, "*", SearchOption.AllDirectories))
        {
            files.Add(new OfflineFile(Path.GetRelativePath(work, path).Replace('\\', '/'),
                await FileHashing.Sha256FileAsync(path, cancellationToken).ConfigureAwait(false), new FileInfo(path).Length));
        }

        files.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        var index = new OfflineIndex(1, DateTimeOffset.UtcNow, items, files, skipped);
        await File.WriteAllBytesAsync(Path.Combine(work, IndexFileName),
            JsonSerializer.SerializeToUtf8Bytes(index, OfflineIndexJsonContext.Default.OfflineIndex), cancellationToken).ConfigureAwait(false);

        // Depois do índice: o aplicativo não é um instalador e não entra na lista do que será conferido.
        var standalone = CopyApplication(work);
        var readme = new StringBuilder("Pacote offline do WinProvision Store\r\n\r\n");
        readme.Append(standalone
            ? $"Para instalar: extraia o ZIP inteiro numa pasta e execute {ScriptFileName}.\r\n\r\n"
            : "Para instalar: no WinProvision Store, Coleção de pacotes > Instalar pacote offline.\r\n\r\n");
        foreach (var item in items)
            readme.Append($"- {item.Name} {item.Version}{(item.Note is null ? "" : $" ({item.Note})")}\r\n");
        foreach (var item in skipped)
            readme.Append($"- FICOU DE FORA: {item.Name}: {item.Reason}\r\n");
        await File.WriteAllTextAsync(Path.Combine(work, ReadmeFileName), readme.ToString(), new UTF8Encoding(true), cancellationToken).ConfigureAwait(false);
        return standalone;
    }

    // Instalador já vem comprimido e vai como está; a CLI e o elevador encolhem bastante. O destino só é trocado quando o ZIP está completo.
    private static async Task WriteZipAsync(string work, string zipPath, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(zipPath)!);
        var temporary = zipPath + ".tmp";
        try
        {
            await using (var output = File.Create(temporary))
            using (var archive = new ZipArchive(output, ZipArchiveMode.Create))
            {
                foreach (var path in Directory.GetFiles(work, "*", SearchOption.AllDirectories))
                {
                    var name = Path.GetRelativePath(work, path).Replace('\\', '/');
                    var entry = archive.CreateEntry(name,
                        name.StartsWith(ApplicationFolder + "/", StringComparison.Ordinal) ? CompressionLevel.Optimal : CompressionLevel.NoCompression);
                    await using var target = entry.Open();
                    await using var source = File.OpenRead(path);
                    await source.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
                }
            }

            File.Move(temporary, zipPath, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}

public sealed record OfflineFile(string Path, string Sha256, long Size);

public sealed record OfflineIndex(int Version, DateTimeOffset Created, IReadOnlyList<OfflineItem> Items,
    IReadOnlyList<OfflineFile> Files, IReadOnlyList<OfflineSkipped> Skipped);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(OfflineIndex))]
public sealed partial class OfflineIndexJsonContext : JsonSerializerContext;
