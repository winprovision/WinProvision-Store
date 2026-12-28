using System.Text;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Process;
using WinProvision.Extensions.WinPe.Ffu;

namespace WinProvision.Extensions.WinPe.Disk;

/// <summary>Metadados de volume lidos de um volume montado no WinPE.</summary>
public sealed record WinPeMountedVolumeMetadata(
    bool IsReady,
    string? FileSystem,
    string? VolumeLabel,
    long? AvailableFreeBytes);

/// <summary>Abstração mínima para ler metadados de volume e assinatura BitLocker do VBR sem E/S real em testes.</summary>
public interface IWinPeVolumeMetadataReader
{
    WinPeMountedVolumeMetadata? ReadVolume(string volumeRoot);
    bool? HasBitLockerVbrSignature(string volumeRoot);
    bool FileExists(string path);
}

/// <summary>Implementação real de <see cref="IWinPeVolumeMetadataReader"/> para uso no WinPE.</summary>
public sealed class RealWinPeVolumeMetadataReader : IWinPeVolumeMetadataReader
{
    private static readonly byte[] BitLockerOemId = "-FVE-FS-"u8.ToArray();

    public static RealWinPeVolumeMetadataReader Instance { get; } = new();

    public WinPeMountedVolumeMetadata? ReadVolume(string volumeRoot)
    {
        var root = WinPeDiskSelector.NormalizeVolumeRoot(volumeRoot);
        if (root is null)
            return null;

        try
        {
            var drive = new DriveInfo(root);
            if (!drive.IsReady)
                return new WinPeMountedVolumeMetadata(false, null, null, null);

            return new WinPeMountedVolumeMetadata(
                IsReady: true,
                FileSystem: drive.DriveFormat,
                VolumeLabel: drive.VolumeLabel,
                AvailableFreeBytes: drive.AvailableFreeSpace);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    public bool? HasBitLockerVbrSignature(string volumeRoot)
    {
        var root = WinPeDiskSelector.NormalizeVolumeRoot(volumeRoot);
        if (root is null)
            return null;

        try
        {
            var devicePath = $@"\\.\{root[0]}:";
            using var stream = new FileStream(devicePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            Span<byte> bootSector = stackalloc byte[512];
            var read = stream.Read(bootSector);
            if (read < 11)
                return null;

            return HasBitLockerSignatureInBootSector(bootSector[..read]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    public bool FileExists(string path) => File.Exists(path);

    /// <summary>Confere o OEM ID <c>-FVE-FS-</c> no offset 3 do Volume Boot Record (VBR).</summary>
    public static bool HasBitLockerSignatureInBootSector(ReadOnlySpan<byte> bootSector) =>
        bootSector.Length >= 11 && bootSector.Slice(3, BitLockerOemId.Length).SequenceEqual(BitLockerOemId);
}

/// <summary>
/// Coleta as partições reais do disco do SO para o planejador: rótulo, letra, sistema de arquivos (NTFS),
/// espaço livre, <c>SHRINK QUERYMAX</c> (via <c>diskpart /s</c>) e BitLocker (<c>manage-bde</c> + fallback VBR).
/// </summary>
public sealed class WinPeOsPartitionCollector : IWinPeOsPartitionCollector
{
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(45);

    private readonly IProcessRunner _processRunner;
    private readonly IWinPePartitionFileSystem _fileSystem;
    private readonly IWinPeVolumeMetadataReader _volumeReader;
    private readonly string _diskpartPath;
    private readonly string _manageBdePath;
    private readonly string _scriptTempDirectory;

    public WinPeOsPartitionCollector(
        IProcessRunner processRunner,
        IWinPePartitionFileSystem? fileSystem = null,
        IWinPeVolumeMetadataReader? volumeReader = null,
        string? diskpartPath = null,
        string? manageBdePath = null,
        string? scriptTempDirectory = null)
    {
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _fileSystem = fileSystem ?? RealWinPePartitionFileSystem.Instance;
        _volumeReader = volumeReader ?? RealWinPeVolumeMetadataReader.Instance;
        _diskpartPath = string.IsNullOrWhiteSpace(diskpartPath)
            ? Path.Combine(Environment.SystemDirectory, "diskpart.exe")
            : diskpartPath;
        _manageBdePath = string.IsNullOrWhiteSpace(manageBdePath)
            ? Path.Combine(Environment.SystemDirectory, "manage-bde.exe")
            : manageBdePath;
        _scriptTempDirectory = string.IsNullOrWhiteSpace(scriptTempDirectory)
            ? Path.GetTempPath()
            : scriptTempDirectory;
    }

    public async Task<OperationResult<WinPeOsPartitionsSnapshot>> CollectAsync(
        WinPeDiskInfo osDisk,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(osDisk);

        var entries = osDisk.Partitions ?? [];
        var warnings = new List<string>();
        var results = new List<WinPeExistingPartitionInfo>(entries.Count);
        var hasBitLockerOnOsDisk = false;

        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var root = WinPeDiskSelector.NormalizeVolumeRoot(entry.VolumeRoot);
            string? fileSystem = null;
            string? label = null;
            long? freeBytes = null;
            int? maxShrinkableMb = null;
            var hasBitLocker = false;

            if (root is not null && !root.Equals("X:\\", StringComparison.OrdinalIgnoreCase))
            {
                var meta = _volumeReader.ReadVolume(root);
                if (meta is { IsReady: true })
                {
                    fileSystem = meta.FileSystem;
                    label = meta.VolumeLabel;
                    freeBytes = meta.AvailableFreeBytes;
                }

                hasBitLocker = await DetectBitLockerAsync(root, warnings, cancellationToken).ConfigureAwait(false);
                if (hasBitLocker)
                    hasBitLockerOnOsDisk = true;

                var isNtfs = string.Equals(fileSystem, "NTFS", StringComparison.OrdinalIgnoreCase);
                if (isNtfs && !hasBitLocker && WinPeDiskpartScriptBuilder.TryNormalizeDriveLetter(root[0], out var letter))
                {
                    maxShrinkableMb = await QueryShrinkMaxMbAsync(letter, warnings, cancellationToken).ConfigureAwait(false);
                }
            }

            results.Add(new WinPeExistingPartitionInfo(
                PartitionId: entry.PartitionId,
                SizeBytes: entry.LengthBytes,
                VolumeRoot: root,
                FileSystem: fileSystem,
                VolumeLabel: label,
                HasBitLocker: hasBitLocker,
                MaxShrinkableMb: maxShrinkableMb,
                AvailableFreeBytes: freeBytes));
        }

        // Também verifica volumes montados no disco que eventualmente não tenham sido casados por offset.
        var checkedRoots = results
            .Select(r => r.VolumeRoot)
            .Where(r => r is not null)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var rawRoot in osDisk.VolumeRoots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var root = WinPeDiskSelector.NormalizeVolumeRoot(rawRoot);
            if (root is null
                || root.Equals("X:\\", StringComparison.OrdinalIgnoreCase)
                || !checkedRoots.Add(root))
            {
                continue;
            }

            if (await DetectBitLockerAsync(root, warnings, cancellationToken).ConfigureAwait(false))
                hasBitLockerOnOsDisk = true;
        }

        return OperationResults.Ok(new WinPeOsPartitionsSnapshot(results, hasBitLockerOnOsDisk, warnings));
    }

    private async Task<bool> DetectBitLockerAsync(
        string normalizedRoot,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        // 1. Checagem rápida de VBR (-FVE-FS-), funciona mesmo sem WinPE-SecureStartup/manage-bde.
        if (_volumeReader.HasBitLockerVbrSignature(normalizedRoot) == true)
            return true;

        // 2. Se manage-bde.exe estiver disponível no WinPE, consulta status completo.
        if (!_volumeReader.FileExists(_manageBdePath))
            return false;

        try
        {
            var volumeArg = normalizedRoot[..2];
            var run = await _processRunner.RunAsync(
                new ProcessRunOptions(
                    FileName: _manageBdePath,
                    Arguments: ["-status", volumeArg],
                    Timeout: CommandTimeout,
                    CloseStandardInput: true),
                cancellationToken).ConfigureAwait(false);

            if (!run.TimedOut && run.ExitCode == 0)
                return WinPeFfuEnvironmentProbe.IsBitLockerActiveFromManageBdeOutput(run.StandardOutput);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            warnings.Add($"Não foi possível consultar manage-bde em '{normalizedRoot}': {ex.Message}");
        }

        return false;
    }

    private async Task<int?> QueryShrinkMaxMbAsync(
        char volumeLetter,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        var scriptResult = WinPeDiskpartScriptBuilder.BuildQueryShrinkMaxScript(volumeLetter);
        if (!scriptResult.IsSuccess || scriptResult.Value is null)
            return null;

        var scriptPath = Path.Combine(_scriptTempDirectory, $"winpe-shrink-query-{Guid.NewGuid():N}.txt");
        try
        {
            _fileSystem.CreateDirectory(_scriptTempDirectory);
            _fileSystem.WriteAllText(scriptPath, scriptResult.Value);

            var run = await _processRunner.RunAsync(
                new ProcessRunOptions(
                    FileName: _diskpartPath,
                    Arguments: ["/s", scriptPath],
                    Timeout: CommandTimeout,
                    CloseStandardInput: true,
                    OemOutput: true),
                cancellationToken).ConfigureAwait(false);

            if (run.TimedOut)
            {
                warnings.Add($"SHRINK QUERYMAX excedeu o tempo limite no volume '{volumeLetter}:\\'.");
                return null;
            }

            if (run.ExitCode != 0)
            {
                warnings.Add($"SHRINK QUERYMAX retornou código {run.ExitCode} no volume '{volumeLetter}:\\'.");
                return null;
            }

            if (WinPeDiskpartScriptBuilder.TryParseShrinkQueryMaxMb(run.StandardOutput, out var maxMb))
                return maxMb;

            warnings.Add($"Não foi possível interpretar o valor de SHRINK QUERYMAX no volume '{volumeLetter}:\\'.");
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            warnings.Add($"Falha ao executar SHRINK QUERYMAX no volume '{volumeLetter}:\\': {ex.Message}");
            return null;
        }
        finally
        {
            try
            {
                _fileSystem.DeleteFile(scriptPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
