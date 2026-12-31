using System.Security.Cryptography;
using System.Text;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;

namespace WinProvision.Extensions.WinPe.Disk;

/// <summary>Implementação real de <see cref="IWinPePartitionFileSystem"/> para uso em runtime no WinPE.</summary>
public sealed class RealWinPePartitionFileSystem : IWinPePartitionFileSystem
{
    public static RealWinPePartitionFileSystem Instance { get; } = new();

    public bool DirectoryExists(string path) => Directory.Exists(path);
    public bool FileExists(string path) => File.Exists(path);
    public void CreateDirectory(string path) => Directory.CreateDirectory(path);

    public string? ReadAllText(string path) =>
        File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null;

    public byte[]? ReadAllBytes(string path) => File.Exists(path) ? File.ReadAllBytes(path) : null;

    public void WriteAllText(string path, string content)
    {
        var parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        stream.Write(new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content));
        stream.Flush(flushToDisk: true);
    }

    public async Task CopyFileAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken = default)
    {
        var parent = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);

        await using var source = new FileStream(
            sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var dest = new FileStream(
            destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.Asynchronous);
        await source.CopyToAsync(dest, 1 << 20, cancellationToken).ConfigureAwait(false);
        // Sem isto a cópia pode ficar só no cache: a conferência do hash passa e uma queda de energia perde a imagem.
        dest.Flush(flushToDisk: true);
    }

    public void DeleteFile(string path)
    {
        if (File.Exists(path))
            File.Delete(path);
    }

    public void DeleteDirectory(string path, bool recursive)
    {
        if (Directory.Exists(path))
            Directory.Delete(path, recursive);
    }

    public long GetFileLength(string path) => new FileInfo(path).Length;

    public long? GetAvailableFreeSpace(string volumeRoot)
    {
        var root = WinPeDiskSelector.NormalizeVolumeRoot(volumeRoot);
        if (root is null)
            return null;

        try
        {
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    public async Task<string> ComputeHashHexAsync(string path, bool useSha256, CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan);
#pragma warning disable CA5350 // Catálogo 24H2 da Microsoft publica apenas SHA-1.
        var hash = useSha256
            ? await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false)
            : await SHA1.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
#pragma warning restore CA5350
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}

/// <summary>
/// Detecta uma partição <c>WP_STAGE</c> válida no disco alvo após queda de energia ou reinício
/// no meio da estratégia <c>stageOnTargetDisk</c>, permitindo retomar sem rebaixar o ESD.
/// </summary>
public sealed class WinPeStageRecoveryDetector
{
    private readonly IWinPePartitionFileSystem _fileSystem;

    public WinPeStageRecoveryDetector(IWinPePartitionFileSystem? fileSystem = null)
    {
        _fileSystem = fileSystem ?? RealWinPePartitionFileSystem.Instance;
    }

    public async Task<OperationResult<WinPeStageRecoveryInfo?>> DetectAsync(
        WinPeDiskInfo osDisk,
        IReadOnlyList<WinPeExistingPartitionInfo> existingPartitions,
        Guid expectedMediaId,
        WindowsImage? expectedImage = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(osDisk);
        ArgumentNullException.ThrowIfNull(existingPartitions);

        if (expectedMediaId == Guid.Empty)
        {
            return OperationResults.Fail<WinPeStageRecoveryInfo?>(
                OperationErrorCode.InvalidArgument,
                "O identificador da mídia (mediaId) não pode ser vazio.");
        }

        if (osDisk.PartitionStyle != WinPeDiskPartitionStyle.Gpt)
            return OperationResults.Ok<WinPeStageRecoveryInfo?>(null);

        string? discarded = null;
        foreach (var partition in existingPartitions)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (partition.PartitionId == Guid.Empty)
                continue;

            if (!string.Equals(partition.VolumeLabel, WinPeStageState.DefaultStageLabel, StringComparison.OrdinalIgnoreCase))
                continue;

            var root = WinPeDiskSelector.NormalizeVolumeRoot(partition.VolumeRoot);
            if (root is null || root.Equals("X:\\", StringComparison.OrdinalIgnoreCase))
                continue;

            if (!WinPeDiskpartScriptBuilder.TryNormalizeDriveLetter(root[0], out var stageLetter))
                continue;

            var stageFolder = Path.Combine(root, WinPeStageState.DefaultFolderName);
            var statePath = Path.Combine(stageFolder, WinPeStageState.DefaultStateFileName);
            var stateJson = _fileSystem.ReadAllText(statePath);
            if (stateJson is null)
            {
                discarded = $"WP_STAGE em {root} não foi aproveitada: o stage-state.json não existe.";
                continue;
            }

            var parsed = WinPeConfigSerializer.DeserializeStageState(stateJson);
            if (!parsed.IsSuccess || parsed.Value is null)
            {
                discarded = $"WP_STAGE em {root} não foi aproveitada: o stage-state.json está ilegível.";
                continue;
            }

            var state = parsed.Value;
            if (state.SchemaVersion != WinPeStageState.CurrentSchemaVersion
                || state.MediaId != expectedMediaId
                || state.SizeBytes <= 0
                || !WindowsImageSource.IsSafeFileName(state.EsdFileName)
                || !WindowsImageSource.IsHash(state.Hash))
            {
                discarded = $"WP_STAGE em {root} não foi aproveitada: o stage-state.json é inválido ou de outra mídia.";
                continue;
            }

            if (state.StagePartitionId.HasValue && state.StagePartitionId.Value != partition.PartitionId)
            {
                discarded = $"WP_STAGE em {root} não foi aproveitada: o identificador da partição mudou.";
                continue;
            }

            if (!MatchesDiskIdentity(state, osDisk))
            {
                discarded = $"WP_STAGE em {root} não foi aproveitada: o disco não é o registrado.";
                continue;
            }

            if (expectedImage is not null
                && (!string.Equals(state.Hash, expectedImage.Hash, StringComparison.OrdinalIgnoreCase)
                    || state.SizeBytes != expectedImage.SizeBytes))
            {
                discarded = $"WP_STAGE em {root} não foi aproveitada: a imagem não é a escolhida agora.";
                continue;
            }

            var imagePath = Path.Combine(stageFolder, state.EsdFileName);
            if (!_fileSystem.FileExists(imagePath))
            {
                discarded = $"WP_STAGE em {root} não foi aproveitada: o arquivo da imagem não existe.";
                continue;
            }

            if (_fileSystem.GetFileLength(imagePath) != state.SizeBytes)
            {
                discarded = $"WP_STAGE em {root} não foi aproveitada: o tamanho da imagem não confere.";
                continue;
            }

            var useSha256 = state.Hash.Length == 64;
            var actualHash = await _fileSystem.ComputeHashHexAsync(imagePath, useSha256, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(actualHash, state.Hash, StringComparison.OrdinalIgnoreCase))
            {
                discarded = $"WP_STAGE em {root} não foi aproveitada: o hash da imagem não confere.";
                continue;
            }

            return OperationResults.Ok<WinPeStageRecoveryInfo?>(new WinPeStageRecoveryInfo(
                DiskNumber: osDisk.DiskNumber,
                StagePartitionId: partition.PartitionId,
                StageVolumeLetter: stageLetter,
                StageFolderPath: stageFolder,
                ImageFilePath: imagePath,
                State: state));
        }

        return OperationResults.Ok<WinPeStageRecoveryInfo?>(null, discarded);
    }

    private static bool MatchesDiskIdentity(WinPeStageState state, WinPeDiskInfo disk)
    {
        var expectedSerial = Normalize(state.TargetDiskSerial);
        var actualSerial = Normalize(disk.SerialNumber);
        if (expectedSerial.Length > 0 || actualSerial.Length > 0)
            return string.Equals(expectedSerial, actualSerial, StringComparison.Ordinal);

        return state.TargetDiskNumber == disk.DiskNumber
            && string.Equals(Normalize(state.TargetDiskModel), Normalize(disk.Model), StringComparison.Ordinal);
    }

    private static string Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();
}
