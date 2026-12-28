using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using WinProvision.Core.Storage;
using WinProvision.Extensions.WinPe.Disk;

namespace WinProvision.Extensions.WinPe.Build;

/// <summary>Resultado da consulta aos discos físicos que hospedam a partição de sistema/boot do Windows em execução.</summary>
public sealed record WinPeSystemBootProbeResult(
    bool Succeeded,
    IReadOnlySet<int> DiskNumbers,
    string? Error = null);

/// <summary>
/// Contexto do sistema operacional em execução usado pelo <see cref="WinPeUsbMediaCreator"/> para proteger
/// discos do sistema, executável, pasta temporária e detectar letras de unidade realmente ocupadas.
/// </summary>
public interface IWinPeUsbHostContext
{
    string SystemDirectory { get; }
    string ExecutableDirectory { get; }
    string TempDirectory { get; }
    WinPeSystemBootProbeResult ProbeSystemBootDisks();
    IReadOnlySet<char> GetOccupiedDriveLetters();
}

/// <summary>Implementação real em Windows de <see cref="IWinPeUsbHostContext"/> compatível com NativeAOT.</summary>
public sealed partial class RealWinPeUsbHostContext : IWinPeUsbHostContext
{
    private const string SetupRegistryKey = @"SYSTEM\Setup";
    private const string SystemPartitionValueName = "SystemPartition";

    private const uint GenericRead = 0x80000000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint FileShareDelete = 0x00000004;
    private const uint OpenExisting = 3;
    private const uint IoctlVolumeGetVolumeDiskExtents = 0x00560000;

    private const int ErrorAccessDenied = 5;
    private const int ErrorInsufficientBuffer = 122;
    private const int ErrorMoreData = 234;

    private readonly IRegistryService _registry;

    public RealWinPeUsbHostContext(IRegistryService? registry = null)
    {
        _registry = registry ?? new WindowsRegistryService();
    }

    public string SystemDirectory => Environment.SystemDirectory;

    public string ExecutableDirectory => AppContext.BaseDirectory;

    public string TempDirectory => Path.GetTempPath();

    public WinPeSystemBootProbeResult ProbeSystemBootDisks()
    {
        var systemPartition = _registry.GetString(RegistryHive.LocalMachine, SetupRegistryKey, SystemPartitionValueName);
        if (string.IsNullOrWhiteSpace(systemPartition))
        {
            return new WinPeSystemBootProbeResult(
                Succeeded: false,
                DiskNumbers: new HashSet<int>(),
                Error: @"Valor HKLM\SYSTEM\Setup\SystemPartition ausente ou vazio.");
        }

        var trimmed = systemPartition.Trim();
        var devicePath = trimmed.StartsWith(@"\\?\", StringComparison.Ordinal)
            ? trimmed
            : trimmed.StartsWith('\\')
                ? $@"\\?\GLOBALROOT{trimmed}"
                : $@"\\?\GLOBALROOT\{trimmed}";

        using var handle = OpenDeviceHandle(devicePath, out var openError);
        if (handle.IsInvalid)
        {
            return new WinPeSystemBootProbeResult(
                Succeeded: false,
                DiskNumbers: new HashSet<int>(),
                Error: $"Falha ao abrir a partição de sistema '{trimmed}' (Win32 {openError}).");
        }

        if (!TryQueryVolumeDiskExtents(handle, out var diskNumbers, out var ioctlError) || diskNumbers.Count == 0)
        {
            return new WinPeSystemBootProbeResult(
                Succeeded: false,
                DiskNumbers: new HashSet<int>(),
                Error: $"IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS falhou na partição de sistema '{trimmed}' (Win32 {ioctlError}).");
        }

        return new WinPeSystemBootProbeResult(
            Succeeded: true,
            DiskNumbers: new HashSet<int>(diskNumbers));
    }

    public IReadOnlySet<char> GetOccupiedDriveLetters()
    {
        var occupied = new HashSet<char>();
        foreach (var drive in Environment.GetLogicalDrives())
        {
            if (drive.Length >= 2 && char.IsAsciiLetter(drive[0]) && drive[1] == ':')
                occupied.Add(char.ToUpperInvariant(drive[0]));
        }

        return occupied;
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

    private static unsafe bool TryQueryVolumeDiskExtents(
        SafeFileHandle handle,
        out IReadOnlyList<int> diskNumbers,
        out int lastError)
    {
        var size = 256;
        while (size <= 65536)
        {
            var output = new byte[size];
            fixed (byte* pOut = output)
            {
                var ok = DeviceIoControl(
                    handle,
                    IoctlVolumeGetVolumeDiskExtents,
                    null,
                    0,
                    pOut,
                    (uint)output.Length,
                    out var returned,
                    nint.Zero);

                if (ok)
                {
                    lastError = 0;
                    return Win32StorageParsers.TryParseVolumeDiskExtents(output.AsSpan(0, (int)returned), out diskNumbers);
                }

                lastError = Marshal.GetLastPInvokeError();
                if (lastError is not (ErrorInsufficientBuffer or ErrorMoreData))
                {
                    diskNumbers = [];
                    return false;
                }
            }

            size *= 2;
        }

        diskNumbers = [];
        lastError = ErrorInsufficientBuffer;
        return false;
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
