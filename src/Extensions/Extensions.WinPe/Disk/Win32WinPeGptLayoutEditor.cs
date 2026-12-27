using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;

namespace WinProvision.Extensions.WinPe.Disk;

/// <summary>
/// Implementação Win32 (<c>LibraryImport</c>, NativeAOT) de <see cref="IWinPeGptLayoutEditor"/>:
/// desmonta os volumes das partições antigas, remove-as por <c>PartitionId</c> GPT via
/// <c>IOCTL_DISK_SET_DRIVE_LAYOUT_EX</c> + <c>IOCTL_DISK_UPDATE_PROPERTIES</c> sem tocar em <c>WP_STAGE</c>,
/// e relê o layout para confirmar que apenas <c>WP_STAGE</c> restou.
/// </summary>
public sealed partial class Win32WinPeGptLayoutEditor : IWinPeGptLayoutEditor
{
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint FileShareDelete = 0x00000004;
    private const uint OpenExisting = 3;

    // Códigos IOCTL/FSCTL oficiais (Windows SDK winioctl.h).
    private const uint IoctlDiskGetDriveLayoutEx = 0x00070050;
    private const uint IoctlDiskSetDriveLayoutEx = 0x0007C054;
    private const uint IoctlDiskUpdateProperties = 0x00070140;
    private const uint FsctlLockVolume = 0x00090018;
    private const uint FsctlDismountVolume = 0x00090020;

    private const int ErrorInsufficientBuffer = 122;
    private const int ErrorMoreData = 234;

    private const int LockAttempts = 10;
    private static readonly TimeSpan LockRetryDelay = TimeSpan.FromMilliseconds(500);

    private readonly IWinPeDiskProbe _diskProbe;

    public Win32WinPeGptLayoutEditor(IWinPeDiskProbe? diskProbe = null)
    {
        _diskProbe = diskProbe ?? new Win32WinPeDiskProbe();
    }

    public async Task<OperationResult> DeletePartitionsExceptAsync(WinPeSelectiveDeleteGptRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.DiskNumber < 0)
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "Número de disco inválido.");
        if (request.PreservePartitionId == Guid.Empty)
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "PartitionId de WP_STAGE inválido.");
        if (!WinPeDiskpartScriptBuilder.TryNormalizeDriveLetter(request.PreserveVolumeLetter, out var preserveLetter))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, $"Letra de WP_STAGE inválida: '{request.PreserveVolumeLetter}'.");

        // 1. Reler snapshot imediatamente antes para validar conjunto exato de GUIDs e volumes a desmontar.
        var preProbe = await _diskProbe.ProbeAsync(CancellationToken.None).ConfigureAwait(false);
        if (!preProbe.IsSuccess || preProbe.Value is null)
            return OperationResult.Fail(preProbe.ErrorCode, preProbe.Message ?? "Falha ao reler snapshot antes da exclusão seletiva.");

        var preCheck = ValidateExactPartitionSet(preProbe.Value, request, preserveLetter, out var volumesToDismount);
        if (!preCheck.IsSuccess)
            return preCheck;

        var devicePath = $@"\\.\PhysicalDrive{request.DiskNumber}";
        var lockedVolumeHandles = new List<SafeFileHandle>(volumesToDismount.Count);

        try
        {
            // 2. Bloquear e desmontar cada volume que será removido (nunca desmontar WP_STAGE).
            foreach (var volumeRoot in volumesToDismount)
            {
                var volDevice = $@"\\.\{volumeRoot[0]}:";
                var volHandle = CreateFile(
                    volDevice,
                    GenericRead | GenericWrite,
                    FileShareRead | FileShareWrite | FileShareDelete,
                    nint.Zero,
                    OpenExisting,
                    0,
                    nint.Zero);

                if (volHandle.IsInvalid)
                {
                    var err = Marshal.GetLastPInvokeError();
                    volHandle.Dispose();
                    return OperationResult.Fail(
                        OperationErrorCode.Unknown,
                        $"Falha ao abrir volume '{volumeRoot}' para desmontagem (Win32 {err}).");
                }

                lockedVolumeHandles.Add(volHandle);

                // O bloqueio falha enquanto houver arquivo aberto no volume; no WinPE isso costuma ser passageiro.
                var locked = false;
                var lockErr = 0;
                for (var attempt = 1; !locked && attempt <= LockAttempts; attempt++)
                {
                    if (attempt > 1)
                        await Task.Delay(LockRetryDelay).ConfigureAwait(false);
                    locked = TryDeviceIoControl(volHandle, FsctlLockVolume, ReadOnlySpan<byte>.Empty, Span<byte>.Empty, out _, out lockErr);
                }

                if (!locked)
                {
                    return OperationResult.Fail(
                        OperationErrorCode.Unknown,
                        $"Falha em FSCTL_LOCK_VOLUME no volume '{volumeRoot}' (Win32 {lockErr}).");
                }

                if (!TryDeviceIoControl(volHandle, FsctlDismountVolume, ReadOnlySpan<byte>.Empty, Span<byte>.Empty, out _, out var dismountErr))
                {
                    return OperationResult.Fail(
                        OperationErrorCode.Unknown,
                        $"Falha em FSCTL_DISMOUNT_VOLUME no volume '{volumeRoot}' (Win32 {dismountErr}).");
                }
            }

            // 3. Ler o layout GPT bruto diretamente do disco físico, validar novamente os GUIDs e filtrar só WP_STAGE.
            using var diskHandle = CreateFile(
                devicePath,
                GenericRead | GenericWrite,
                FileShareRead | FileShareWrite | FileShareDelete,
                nint.Zero,
                OpenExisting,
                0,
                nint.Zero);

            if (diskHandle.IsInvalid)
            {
                var err = Marshal.GetLastPInvokeError();
                return OperationResult.Fail(
                    OperationErrorCode.Unknown,
                    $"Falha ao abrir '{devicePath}' para escrita de layout GPT (Win32 {err}).");
            }

            if (!TryReadRawDriveLayoutEx(diskHandle, out var rawLayout, out var readErr))
            {
                return OperationResult.Fail(
                    OperationErrorCode.Unknown,
                    $"IOCTL_DISK_GET_DRIVE_LAYOUT_EX falhou em '{devicePath}' (Win32 {readErr}).");
            }

            var keepSet = new HashSet<Guid> { request.PreservePartitionId };
            if (!Win32StorageParsers.TryBuildFilteredGptDriveLayoutEx(rawLayout, keepSet, out var filteredLayout, out var rawIds))
            {
                return OperationResult.Fail(
                    OperationErrorCode.InvalidArgument,
                    $"Não foi possível montar o novo layout GPT preservando '{request.PreservePartitionId}'.");
            }

            var expectedSet = new HashSet<Guid>(request.ExpectedOldPartitionIds) { request.PreservePartitionId };
            if (rawIds.Count != expectedSet.Count || !rawIds.All(expectedSet.Contains))
            {
                return OperationResult.Fail(
                    OperationErrorCode.InvalidArgument,
                    "Abortado: o conjunto de GUIDs lido em IOCTL_DISK_GET_DRIVE_LAYOUT_EX divergiu do conjunto esperado.");
            }

            // 4. Aplicar novo layout GPT (somente WP_STAGE) e atualizar propriedades do disco.
            if (!TryDeviceIoControl(diskHandle, IoctlDiskSetDriveLayoutEx, filteredLayout, Span<byte>.Empty, out _, out var setErr))
            {
                return OperationResult.Fail(
                    OperationErrorCode.Unknown,
                    $"IOCTL_DISK_SET_DRIVE_LAYOUT_EX falhou em '{devicePath}' (Win32 {setErr}).");
            }

            if (!TryDeviceIoControl(diskHandle, IoctlDiskUpdateProperties, ReadOnlySpan<byte>.Empty, Span<byte>.Empty, out _, out var updErr))
            {
                return OperationResult.Fail(
                    OperationErrorCode.Unknown,
                    $"IOCTL_DISK_UPDATE_PROPERTIES falhou em '{devicePath}' (Win32 {updErr}).");
            }
        }
        finally
        {
            foreach (var handle in lockedVolumeHandles)
                handle.Dispose();
        }

        // 5. Reler o snapshot após a escrita e confirmar que SOMENTE WP_STAGE restou.
        return await WinPeDiskSettle.WaitAsync(
            _diskProbe,
            snapshot => VerifyOnlyPreservedPartitionRemains(snapshot, request.DiskNumber, request.PreservePartitionId, preserveLetter),
            WinPeDiskSettle.DefaultDelay,
            TimeProvider.System).ConfigureAwait(false);
    }

    internal static OperationResult ValidateExactPartitionSet(
        WinPeDiskProbeSnapshot snapshot,
        WinPeSelectiveDeleteGptRequest request,
        char preserveLetter,
        out List<string> volumesToDismount)
    {
        volumesToDismount = [];

        var disk = snapshot.Disks.FirstOrDefault(d => d.DiskNumber == request.DiskNumber);
        if (disk is null)
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, $"Disco {request.DiskNumber} não encontrado na releitura do layout.");

        if (disk.PartitionStyle != WinPeDiskPartitionStyle.Gpt)
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, $"Disco {request.DiskNumber} não está em GPT ({disk.PartitionStyle}).");

        if (disk.Partitions is null || disk.Partitions.Count == 0)
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, $"Nenhuma partição GPT foi reportada para o disco {request.DiskNumber}.");

        var expectedOldSet = new HashSet<Guid>(request.ExpectedOldPartitionIds);
        if (expectedOldSet.Contains(request.PreservePartitionId))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "Segurança: WP_STAGE não pode constar na lista de partições antigas a remover.");

        var expectedAllSet = new HashSet<Guid>(expectedOldSet) { request.PreservePartitionId };
        var actualIds = new HashSet<Guid>();
        var preserveRoot = $"{preserveLetter}:\\";
        WinPeDiskPartitionEntry? stageEntry = null;

        foreach (var part in disk.Partitions)
        {
            if (part.PartitionId == Guid.Empty)
            {
                return OperationResult.Fail(
                    OperationErrorCode.InvalidArgument,
                    $"Disco {request.DiskNumber} possui partição sem PartitionId GPT válido.");
            }

            actualIds.Add(part.PartitionId);
            if (part.PartitionId == request.PreservePartitionId)
            {
                stageEntry = part;
            }
            else if (!string.IsNullOrWhiteSpace(part.VolumeRoot))
            {
                var root = WinPeDiskSelector.NormalizeVolumeRoot(part.VolumeRoot);
                if (root is not null && !root.Equals(preserveRoot, StringComparison.OrdinalIgnoreCase))
                    volumesToDismount.Add(root);
            }
        }

        if (stageEntry is null)
        {
            return OperationResult.Fail(
                OperationErrorCode.InvalidArgument,
                $"Partição WP_STAGE ({request.PreservePartitionId}) não foi encontrada no disco {request.DiskNumber}.");
        }

        var actualStageRoot = WinPeDiskSelector.NormalizeVolumeRoot(stageEntry.VolumeRoot);
        if (!string.Equals(actualStageRoot, preserveRoot, StringComparison.OrdinalIgnoreCase))
        {
            return OperationResult.Fail(
                OperationErrorCode.InvalidArgument,
                $"Segurança: WP_STAGE ({request.PreservePartitionId}) está montada em '{actualStageRoot ?? "(nenhum)"}' em vez de '{preserveRoot}'.");
        }

        if (!actualIds.SetEquals(expectedAllSet))
        {
            return OperationResult.Fail(
                OperationErrorCode.InvalidArgument,
                $"Abortado antes de apagar: o conjunto atual de partições GPT no disco {request.DiskNumber} ({actualIds.Count}) não corresponde exatamente a {{antigas planejadas}} + {{WP_STAGE}} ({expectedAllSet.Count}).");
        }

        return OperationResult.Ok();
    }

    internal static OperationResult VerifyOnlyPreservedPartitionRemains(
        WinPeDiskProbeSnapshot snapshot,
        int diskNumber,
        Guid preservePartitionId,
        char preserveLetter)
    {
        var disk = snapshot.Disks.FirstOrDefault(d => d.DiskNumber == diskNumber);
        if (disk is null || disk.PartitionStyle != WinPeDiskPartitionStyle.Gpt)
        {
            return OperationResult.Fail(
                OperationErrorCode.Unknown,
                $"Confirmação pós-exclusão falhou: disco {diskNumber} ausente ou não é GPT.");
        }

        var parts = disk.Partitions ?? [];
        if (parts.Count != 1 || parts[0].PartitionId != preservePartitionId)
        {
            return OperationResult.Fail(
                OperationErrorCode.Unknown,
                $"Confirmação pós-exclusão falhou: esperado somente WP_STAGE ({preservePartitionId}) no disco {diskNumber}, encontrado {parts.Count} partição(ões).");
        }

        var preserveRoot = $"{preserveLetter}:\\";
        var stageRoot = WinPeDiskSelector.NormalizeVolumeRoot(parts[0].VolumeRoot);
        var volumePresent = string.Equals(stageRoot, preserveRoot, StringComparison.OrdinalIgnoreCase)
            || disk.VolumeRoots.Any(r => string.Equals(WinPeDiskSelector.NormalizeVolumeRoot(r), preserveRoot, StringComparison.OrdinalIgnoreCase));

        if (!volumePresent)
        {
            return OperationResult.Fail(
                OperationErrorCode.Unknown,
                $"Confirmação pós-exclusão falhou: volume WP_STAGE '{preserveRoot}' não confirmado no disco {diskNumber}.");
        }

        return OperationResult.Ok();
    }

    private static bool TryReadRawDriveLayoutEx(SafeFileHandle handle, out byte[] rawLayout, out int error)
    {
        var size = 4096;
        while (size <= 1024 * 1024)
        {
            var buffer = new byte[size];
            if (TryDeviceIoControl(handle, IoctlDiskGetDriveLayoutEx, ReadOnlySpan<byte>.Empty, buffer, out var returned, out error))
            {
                rawLayout = buffer.AsSpan(0, (int)returned).ToArray();
                return true;
            }

            if (error is not (ErrorInsufficientBuffer or ErrorMoreData))
            {
                rawLayout = [];
                return false;
            }

            size *= 2;
        }

        rawLayout = [];
        error = ErrorInsufficientBuffer;
        return false;
    }

    private static unsafe bool TryDeviceIoControl(
        SafeFileHandle handle,
        uint ioControlCode,
        ReadOnlySpan<byte> input,
        Span<byte> output,
        out uint bytesReturned,
        out int lastError)
    {
        fixed (byte* pIn = input)
        fixed (byte* pOut = output)
        {
            var ok = DeviceIoControl(
                handle,
                ioControlCode,
                input.IsEmpty ? null : pIn,
                (uint)input.Length,
                output.IsEmpty ? null : pOut,
                (uint)output.Length,
                out bytesReturned,
                nint.Zero);

            lastError = ok ? 0 : Marshal.GetLastPInvokeError();
            return ok;
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial SafeFileHandle CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        nint lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        nint hTemplateFile);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        void* lpInBuffer,
        uint nInBufferSize,
        void* lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        nint lpOverlapped);
}
