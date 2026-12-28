using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Storage;

namespace WinProvision.Extensions.WinPe.Disk;

/// <summary>
/// Sonda discos físicos, volumes montados e dados de boot do WinPE diretamente via Win32 IOCTLs
/// (compatível com NativeAOT, sem depender de <c>WinPE-StorageWMI</c> nem de texto do <c>diskpart</c>).
/// </summary>
public sealed partial class Win32WinPeDiskProbe : IWinPeDiskProbe
{
    public const string ControlRegistryKey = @"SYSTEM\CurrentControlSet\Control";
    public const string PeFirmwareTypeValueName = "PEFirmwareType";
    public const string PeBootRamdiskSourceDriveValueName = "PEBootRamdiskSourceDrive";

    private const uint GenericRead = 0x80000000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint FileShareDelete = 0x00000004;
    private const uint OpenExisting = 3;

    private const uint DriveRemovable = 2;
    private const uint DriveFixed = 3;
    private const uint DriveRemote = 4;
    private const uint DriveCdRom = 5;
    private const uint DriveRamDisk = 6;

    // Códigos IOCTL oficiais (Windows SDK winioctl.h).
    private const uint IoctlStorageQueryProperty = 0x002D1400;
    private const uint IoctlDiskIsWritable = 0x00070024;
    private const uint IoctlDiskGetDriveLayoutEx = 0x00070050;
    private const uint IoctlDiskGetDriveGeometryEx = 0x000700A0;
    private const uint IoctlDiskGetDiskAttributes = 0x000700F0;
    private const uint IoctlVolumeGetVolumeDiskExtents = 0x00560000;

    private const int StorageDevicePropertyId = 0;
    private const int StorageDeviceSeekPenaltyPropertyId = 7;
    private const int StorageDeviceTrimPropertyId = 8;

    private const int ErrorInvalidFunction = 1;
    private const int ErrorAccessDenied = 5;
    private const int ErrorWriteProtect = 19;
    private const int ErrorNotReady = 21;
    private const int ErrorNotSupported = 50;
    private const int ErrorInsufficientBuffer = 122;
    private const int ErrorMoreData = 234;

    private readonly IRegistryService _registry;

    public Win32WinPeDiskProbe(IRegistryService? registry = null)
    {
        _registry = registry ?? new WindowsRegistryService();
    }

    public Task<OperationResult<WinPeDiskProbeSnapshot>> ProbeAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var firmwareType = ReadFirmwareType();
            var bootRamdiskSourceDrive = NormalizeOptionalDriveRoot(
                _registry.GetString(RegistryHive.LocalMachine, ControlRegistryKey, PeBootRamdiskSourceDriveValueName));

            var (volumes, volumeExtentsByDisk) = ProbeVolumes(cancellationToken);
            var diskNumbers = EnumeratePhysicalDriveNumbers();
            var disks = new List<WinPeDiskInfo>(diskNumbers.Count);

            foreach (var diskNumber in diskNumbers)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var volumeRoots = volumes
                    .Where(v => v.DiskNumbers.Contains(diskNumber))
                    .Select(v => v.RootPath)
                    .OrderBy(r => r, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                volumeExtentsByDisk.TryGetValue(diskNumber, out var diskVolumeExtents);
                disks.Add(ProbePhysicalDrive(diskNumber, volumeRoots, diskVolumeExtents));
            }

            var snapshot = new WinPeDiskProbeSnapshot(
                firmwareType,
                bootRamdiskSourceDrive,
                disks,
                volumes);

            return Task.FromResult(OperationResults.Ok(snapshot));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Task.FromResult(OperationResults.Fail<WinPeDiskProbeSnapshot>(
                OperationErrorCode.Unknown,
                $"Falha inesperada ao sondar discos via Win32: {ex.Message}"));
        }
    }

    private WinPeFirmwareType ReadFirmwareType()
    {
        var raw = _registry.GetString(RegistryHive.LocalMachine, ControlRegistryKey, PeFirmwareTypeValueName);
        if (!int.TryParse(raw, out var value))
            return WinPeFirmwareType.Unknown;

        return value switch
        {
            1 => WinPeFirmwareType.Bios,
            2 => WinPeFirmwareType.Uefi,
            _ => WinPeFirmwareType.Unknown,
        };
    }

    private static (List<WinPeVolumeInfo> Volumes, Dictionary<int, List<(long StartingOffset, string RootPath)>> ExtentsByDisk) ProbeVolumes(CancellationToken cancellationToken)
    {
        var results = new List<WinPeVolumeInfo>();
        var extentsByDisk = new Dictionary<int, List<(long StartingOffset, string RootPath)>>();
        foreach (var root in EnumerateLogicalDriveRoots())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var normalizedRoot = WinPeDiskSelector.NormalizeVolumeRoot(root);
            if (normalizedRoot is null)
                continue;

            // X:\ é o RAMDisk do WinPE; unidades de rede não têm disco físico local.
            if (normalizedRoot.Equals("X:\\", StringComparison.OrdinalIgnoreCase))
                continue;

            var driveType = GetDriveType(normalizedRoot);
            if (driveType == DriveRemote)
                continue;

            if (driveType is DriveCdRom or DriveRamDisk)
            {
                // ISO montada em CD-ROM virtual ou RAMDisk não pertence a nenhum PhysicalDriveN.
                results.Add(new WinPeVolumeInfo(normalizedRoot, []));
                continue;
            }

            if (driveType is not (DriveFixed or DriveRemovable))
                continue;

            var devicePath = $@"\\.\{normalizedRoot[0]}:";
            using var handle = OpenDeviceHandle(devicePath, out var openError);
            if (handle.IsInvalid)
            {
                // Leitor de cartão ou mídia removível vazia retorna ERROR_NOT_READY.
                if (driveType == DriveRemovable && openError == ErrorNotReady)
                {
                    results.Add(new WinPeVolumeInfo(normalizedRoot, []));
                    continue;
                }

                results.Add(new WinPeVolumeInfo(
                    normalizedRoot,
                    [],
                    $"Falha ao abrir volume '{normalizedRoot}' (Win32 {openError})."));
                continue;
            }

            if (TryGetVolumeDiskExtentDetails(handle, out var extents, out var ioctlError))
            {
                var diskNumbers = extents.Select(e => e.DiskNumber).Distinct().OrderBy(n => n).ToList();
                results.Add(new WinPeVolumeInfo(normalizedRoot, diskNumbers));
                foreach (var extent in extents)
                {
                    if (!extentsByDisk.TryGetValue(extent.DiskNumber, out var list))
                    {
                        list = [];
                        extentsByDisk[extent.DiskNumber] = list;
                    }

                    list.Add((extent.StartingOffsetBytes, normalizedRoot));
                }
            }
            else if (driveType == DriveRemovable && ioctlError is ErrorNotReady or ErrorInvalidFunction or ErrorNotSupported)
            {
                results.Add(new WinPeVolumeInfo(normalizedRoot, []));
            }
            else
            {
                results.Add(new WinPeVolumeInfo(
                    normalizedRoot,
                    [],
                    $"IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS falhou em '{normalizedRoot}' (Win32 {ioctlError})."));
            }
        }

        return (results, extentsByDisk);
    }

    private static WinPeDiskInfo ProbePhysicalDrive(
        int diskNumber,
        IReadOnlyList<string> volumeRoots,
        IReadOnlyList<(long StartingOffset, string RootPath)>? diskVolumeExtents)
    {
        var devicePath = $@"\\.\PhysicalDrive{diskNumber}";
        using var handle = OpenDeviceHandle(devicePath, out var openError);
        if (handle.IsInvalid)
        {
            return new WinPeDiskInfo(
                DiskNumber: diskNumber,
                Model: null,
                SerialNumber: null,
                SizeBytes: 0,
                BusType: WinPeStorageBusType.Unknown,
                IsRemovableMedia: false,
                IncursSeekPenalty: null,
                TrimEnabled: null,
                IsReadOnly: false,
                IsOffline: false,
                PartitionStyle: WinPeDiskPartitionStyle.Unknown,
                PartitionCount: 0,
                VolumeRoots: volumeRoots,
                ProbeError: $"Falha ao abrir '{devicePath}' (Win32 {openError}).");
        }

        if (!TryQueryStorageDeviceDescriptor(handle, out var descriptor, out var descError))
        {
            return new WinPeDiskInfo(
                DiskNumber: diskNumber,
                Model: null,
                SerialNumber: null,
                SizeBytes: 0,
                BusType: WinPeStorageBusType.Unknown,
                IsRemovableMedia: false,
                IncursSeekPenalty: null,
                TrimEnabled: null,
                IsReadOnly: false,
                IsOffline: false,
                PartitionStyle: WinPeDiskPartitionStyle.Unknown,
                PartitionCount: 0,
                VolumeRoots: volumeRoots,
                ProbeError: $"IOCTL_STORAGE_QUERY_PROPERTY (DeviceProperty) falhou em '{devicePath}' (Win32 {descError}).");
        }

        var probeErrors = new List<string>();
        var isRemovableOrExternal = descriptor.IsRemovableMedia
            || descriptor.BusType is WinPeStorageBusType.Usb or WinPeStorageBusType.Sd or WinPeStorageBusType.Mmc;

        // Sem resposta (discos virtuais, alguns controladores), o tipo fica desconhecido; quem decide é o seletor.
        bool? incursSeekPenalty = null;
        if (TryQuerySeekPenalty(handle, out var seekPenalty, out _))
            incursSeekPenalty = seekPenalty;

        bool? trimEnabled = null;
        if (TryQueryTrimEnabled(handle, out var trim, out _))
            trimEnabled = trim;

        long sizeBytes = 0;
        if (TryQueryDriveGeometryEx(handle, out var geometrySize, out var bytesPerSector, out var geoError))
        {
            sizeBytes = geometrySize;
        }
        else if (!isRemovableOrExternal)
        {
            probeErrors.Add($"DriveGeometryEx falhou (Win32 {geoError})");
        }

        var isOffline = false;
        var isReadOnly = false;
        if (TryQueryDiskAttributes(handle, out var attrs, out var attrError))
        {
            isOffline = attrs.IsOffline;
            isReadOnly = attrs.IsReadOnly;
        }
        else if (!IsUnsupportedIoctlError(attrError) && !isRemovableOrExternal)
        {
            probeErrors.Add($"DiskAttributes falhou (Win32 {attrError})");
        }

        if (!isReadOnly && !isOffline && IsDiskWriteProtected(handle))
            isReadOnly = true;

        var partitionStyle = WinPeDiskPartitionStyle.Unknown;
        var partitionCount = 0;
        IReadOnlyList<WinPeDiskPartitionEntry> partitions = [];
        if (!isOffline)
        {
            if (TryQueryDriveLayoutEx(handle, out var layout, out var layoutError))
            {
                partitionStyle = layout.PartitionStyle;
                partitionCount = layout.PartitionCount;
                partitions = AttachVolumeRootsToPartitions(layout.Partitions, diskVolumeExtents);
            }
            else if (!isRemovableOrExternal)
            {
                probeErrors.Add($"DriveLayoutEx falhou (Win32 {layoutError})");
            }
        }

        var probeError = probeErrors.Count > 0 ? string.Join("; ", probeErrors) : null;

        return new WinPeDiskInfo(
            DiskNumber: diskNumber,
            Model: descriptor.Model,
            SerialNumber: descriptor.SerialNumber,
            SizeBytes: sizeBytes,
            BusType: descriptor.BusType,
            IsRemovableMedia: descriptor.IsRemovableMedia,
            IncursSeekPenalty: incursSeekPenalty,
            TrimEnabled: trimEnabled,
            IsReadOnly: isReadOnly,
            IsOffline: isOffline,
            PartitionStyle: partitionStyle,
            PartitionCount: partitionCount,
            VolumeRoots: volumeRoots,
            ProbeError: probeError,
            Partitions: partitions,
            BytesPerSector: bytesPerSector);
    }

    private static IReadOnlyList<WinPeDiskPartitionEntry> AttachVolumeRootsToPartitions(
        IReadOnlyList<WinPeDiskPartitionEntry> partitions,
        IReadOnlyList<(long StartingOffset, string RootPath)>? diskVolumeExtents)
    {
        if (partitions.Count == 0 || diskVolumeExtents is null || diskVolumeExtents.Count == 0)
            return partitions;

        var matched = new List<WinPeDiskPartitionEntry>(partitions.Count);
        foreach (var part in partitions)
        {
            string? root = null;
            foreach (var extent in diskVolumeExtents)
            {
                if (extent.StartingOffset == part.StartingOffsetBytes)
                {
                    root = extent.RootPath;
                    break;
                }
            }

            matched.Add(root is null ? part : part with { VolumeRoot = root });
        }

        return matched;
    }

    private static SafeFileHandle OpenDeviceHandle(string devicePath, out int lastError)
    {
        const uint share = FileShareRead | FileShareWrite | FileShareDelete;
        var handle = CreateFile(devicePath, GenericRead, share, nint.Zero, OpenExisting, 0, nint.Zero);
        if (!handle.IsInvalid)
        {
            lastError = 0;
            return handle;
        }

        lastError = Marshal.GetLastPInvokeError();
        if (lastError == ErrorAccessDenied)
        {
            handle.Dispose();
            handle = CreateFile(devicePath, 0, share, nint.Zero, OpenExisting, 0, nint.Zero);
            lastError = handle.IsInvalid ? Marshal.GetLastPInvokeError() : 0;
        }

        return handle;
    }

    private static bool TryQueryStorageDeviceDescriptor(
        SafeFileHandle handle,
        out StorageDeviceDescriptorData descriptor,
        out int error)
    {
        Span<byte> query = stackalloc byte[12];
        BinaryPrimitives.WriteInt32LittleEndian(query, StorageDevicePropertyId);

        if (TryDeviceIoControlDynamic(handle, IoctlStorageQueryProperty, query, 1024, 65536, out var output, out var returned, out error)
            && Win32StorageParsers.TryParseStorageDeviceDescriptor(output.AsSpan(0, (int)returned), out descriptor))
        {
            return true;
        }

        descriptor = default;
        return false;
    }

    private static bool TryQuerySeekPenalty(SafeFileHandle handle, out bool incursSeekPenalty, out int error)
    {
        Span<byte> query = stackalloc byte[12];
        BinaryPrimitives.WriteInt32LittleEndian(query, StorageDeviceSeekPenaltyPropertyId);
        Span<byte> output = stackalloc byte[16];

        if (TryDeviceIoControl(handle, IoctlStorageQueryProperty, query, output, out var returned, out error)
            && Win32StorageParsers.TryParseSeekPenalty(output[..(int)returned], out incursSeekPenalty))
        {
            return true;
        }

        incursSeekPenalty = false;
        return false;
    }

    private static bool TryQueryTrimEnabled(SafeFileHandle handle, out bool trimEnabled, out int error)
    {
        Span<byte> query = stackalloc byte[12];
        BinaryPrimitives.WriteInt32LittleEndian(query, StorageDeviceTrimPropertyId);
        Span<byte> output = stackalloc byte[16];

        if (TryDeviceIoControl(handle, IoctlStorageQueryProperty, query, output, out var returned, out error)
            && Win32StorageParsers.TryParseTrimEnabled(output[..(int)returned], out trimEnabled))
        {
            return true;
        }

        trimEnabled = false;
        return false;
    }

    private static bool TryQueryDriveGeometryEx(SafeFileHandle handle, out long diskSizeBytes, out int bytesPerSector, out int error)
    {
        Span<byte> output = stackalloc byte[256];
        if (TryDeviceIoControl(handle, IoctlDiskGetDriveGeometryEx, ReadOnlySpan<byte>.Empty, output, out var returned, out error)
            && Win32StorageParsers.TryParseDriveGeometryEx(output[..(int)returned], out diskSizeBytes, out bytesPerSector))
        {
            return true;
        }

        diskSizeBytes = 0;
        bytesPerSector = 0;
        return false;
    }

    private static bool TryQueryDriveLayoutEx(SafeFileHandle handle, out DriveLayoutData layout, out int error)
    {
        if (TryDeviceIoControlDynamic(handle, IoctlDiskGetDriveLayoutEx, ReadOnlySpan<byte>.Empty, 4096, 1024 * 1024, out var output, out var returned, out error)
            && Win32StorageParsers.TryParseDriveLayoutEx(output.AsSpan(0, (int)returned), out layout))
        {
            return true;
        }

        layout = default;
        return false;
    }

    private static bool TryQueryDiskAttributes(SafeFileHandle handle, out DiskAttributesData attrs, out int error)
    {
        Span<byte> output = stackalloc byte[32];
        if (TryDeviceIoControl(handle, IoctlDiskGetDiskAttributes, ReadOnlySpan<byte>.Empty, output, out var returned, out error)
            && Win32StorageParsers.TryParseDiskAttributes(output[..(int)returned], out attrs))
        {
            return true;
        }

        attrs = default;
        return false;
    }

    private static bool IsDiskWriteProtected(SafeFileHandle handle)
    {
        if (TryDeviceIoControl(handle, IoctlDiskIsWritable, ReadOnlySpan<byte>.Empty, Span<byte>.Empty, out _, out var error))
            return false;

        return error == ErrorWriteProtect;
    }

    private static bool TryGetVolumeDiskExtentDetails(
        SafeFileHandle handle,
        out IReadOnlyList<VolumeDiskExtentData> extents,
        out int error)
    {
        if (TryDeviceIoControlDynamic(handle, IoctlVolumeGetVolumeDiskExtents, ReadOnlySpan<byte>.Empty, 256, 65536, out var output, out var returned, out error)
            && Win32StorageParsers.TryParseVolumeDiskExtentDetails(output.AsSpan(0, (int)returned), out extents))
        {
            return true;
        }

        extents = [];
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

    private static bool TryDeviceIoControlDynamic(
        SafeFileHandle handle,
        uint ioControlCode,
        ReadOnlySpan<byte> input,
        int initialSize,
        int maxSize,
        out byte[] output,
        out uint bytesReturned,
        out int lastError)
    {
        var size = initialSize;
        while (size <= maxSize)
        {
            output = new byte[size];
            if (TryDeviceIoControl(handle, ioControlCode, input, output, out bytesReturned, out lastError))
                return true;

            if (lastError is not (ErrorInsufficientBuffer or ErrorMoreData))
                return false;

            size *= 2;
        }

        output = [];
        bytesReturned = 0;
        lastError = ErrorInsufficientBuffer;
        return false;
    }

    private static unsafe IReadOnlyList<int> EnumeratePhysicalDriveNumbers()
    {
        var bufferSize = 32768;
        while (bufferSize <= 2 * 1024 * 1024)
        {
            var buffer = new char[bufferSize];
            fixed (char* pBuffer = buffer)
            {
                var chars = QueryDosDevice(null, pBuffer, (uint)buffer.Length);
                if (chars > 0)
                    return Win32StorageParsers.ParsePhysicalDriveNumbers(buffer.AsSpan(0, (int)chars));

                var error = Marshal.GetLastPInvokeError();
                if (error != ErrorInsufficientBuffer)
                    return [];
            }

            bufferSize *= 2;
        }

        return [];
    }

    private static unsafe IReadOnlyList<string> EnumerateLogicalDriveRoots()
    {
        var buffer = new char[512];
        fixed (char* pBuffer = buffer)
        {
            var chars = GetLogicalDriveStrings((uint)buffer.Length, pBuffer);
            if (chars == 0 || chars > buffer.Length)
                return [];

            return Win32StorageParsers.ParseDriveRoots(buffer.AsSpan(0, (int)chars));
        }
    }

    private static bool IsUnsupportedIoctlError(int error) =>
        error is ErrorInvalidFunction or ErrorNotSupported or ErrorNotReady;

    private static string? NormalizeOptionalDriveRoot(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? null : WinPeDiskSelector.NormalizeVolumeRoot(raw);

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

    [LibraryImport("kernel32.dll", EntryPoint = "QueryDosDeviceW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static unsafe partial uint QueryDosDevice(
        string? lpDeviceName,
        char* lpTargetPath,
        uint ucchMax);

    [LibraryImport("kernel32.dll", EntryPoint = "GetDriveTypeW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint GetDriveType(string lpRootPathName);

    [LibraryImport("kernel32.dll", EntryPoint = "GetLogicalDriveStringsW", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static unsafe partial uint GetLogicalDriveStrings(
        uint nBufferLength,
        char* lpBuffer);
}
