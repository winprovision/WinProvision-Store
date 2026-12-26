using System.Buffers.Binary;
using System.Text;
using WinProvision.Contracts.WinPe;

namespace WinProvision.Extensions.WinPe.Disk;

internal readonly record struct StorageDeviceDescriptorData(
    WinPeStorageBusType BusType,
    bool IsRemovableMedia,
    string? Model,
    string? SerialNumber);

internal readonly record struct DriveLayoutData(
    WinPeDiskPartitionStyle PartitionStyle,
    int PartitionCount);

internal readonly record struct DiskAttributesData(
    bool IsOffline,
    bool IsReadOnly);

/// <summary>Parsers binários puros (sem E/S) das estruturas retornadas pelos IOCTLs de armazenamento do Windows.</summary>
internal static class Win32StorageParsers
{
    private const ulong DiskAttributeOffline = 0x0000000000000001UL;
    private const ulong DiskAttributeReadOnly = 0x0000000000000002UL;

    // Layout x64 de DRIVE_LAYOUT_INFORMATION_EX (winioctl.h):
    // 0: PartitionStyle (4), 4: PartitionCount (4), 8: Union MBR/GPT (40), 48: PartitionEntry[n] (144 bytes cada).
    private const int DriveLayoutHeaderSize = 48;
    private const int PartitionEntrySize = 144;
    private const int PartitionEntryLengthOffset = 16;
    private const int PartitionEntryNumberOffset = 24;
    private const int PartitionEntryMbrTypeOffset = 32;

    // Layout x64 de VOLUME_DISK_EXTENTS (winioctl.h):
    // 0: NumberOfDiskExtents (4), 4: padding (4), 8: Extents[n] (24 bytes cada: DiskNumber + pad + Offset + Length).
    private const int VolumeExtentsHeaderSize = 8;
    private const int DiskExtentSize = 24;

    public static bool TryParseStorageDeviceDescriptor(
        ReadOnlySpan<byte> buffer,
        out StorageDeviceDescriptorData result)
    {
        // STORAGE_DEVICE_DESCRIPTOR tem 36 bytes até RawPropertiesLength.
        if (buffer.Length < 36)
        {
            result = default;
            return false;
        }

        var removableMedia = buffer[10] != 0;
        var vendorOffset = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(12, 4));
        var productOffset = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(16, 4));
        var serialOffset = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(24, 4));
        var rawBusType = BinaryPrimitives.ReadInt32LittleEndian(buffer.Slice(28, 4));

        var busType = Enum.IsDefined((WinPeStorageBusType)rawBusType)
            ? (WinPeStorageBusType)rawBusType
            : WinPeStorageBusType.Unknown;

        var vendor = ReadNullTerminatedAscii(buffer, vendorOffset);
        var product = ReadNullTerminatedAscii(buffer, productOffset);
        var serial = ReadNullTerminatedAscii(buffer, serialOffset);

        var model = CombineModel(vendor, product);
        result = new StorageDeviceDescriptorData(busType, removableMedia, model, serial);
        return true;
    }

    public static bool TryParseSeekPenalty(ReadOnlySpan<byte> buffer, out bool incursSeekPenalty)
    {
        // DEVICE_SEEK_PENALTY_DESCRIPTOR: Version (4), Size (4), IncursSeekPenalty (1).
        if (buffer.Length < 9)
        {
            incursSeekPenalty = false;
            return false;
        }

        incursSeekPenalty = buffer[8] != 0;
        return true;
    }

    public static bool TryParseTrimEnabled(ReadOnlySpan<byte> buffer, out bool trimEnabled)
    {
        // DEVICE_TRIM_DESCRIPTOR: Version (4), Size (4), TrimEnabled (1).
        if (buffer.Length < 9)
        {
            trimEnabled = false;
            return false;
        }

        trimEnabled = buffer[8] != 0;
        return true;
    }

    public static bool TryParseDriveGeometryEx(ReadOnlySpan<byte> buffer, out long diskSizeBytes)
    {
        // DISK_GEOMETRY_EX: DISK_GEOMETRY (24 bytes) seguido de DiskSize (Int64, offset 24).
        if (buffer.Length < 32)
        {
            diskSizeBytes = 0;
            return false;
        }

        diskSizeBytes = BinaryPrimitives.ReadInt64LittleEndian(buffer.Slice(24, 8));
        return diskSizeBytes >= 0;
    }

    public static bool TryParseDriveLayoutEx(ReadOnlySpan<byte> buffer, out DriveLayoutData result)
    {
        if (buffer.Length < DriveLayoutHeaderSize)
        {
            result = default;
            return false;
        }

        var rawStyle = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(0, 4));
        var rawCount = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(4, 4));

        var style = rawStyle switch
        {
            0 => WinPeDiskPartitionStyle.Mbr,
            1 => WinPeDiskPartitionStyle.Gpt,
            2 => WinPeDiskPartitionStyle.Raw,
            _ => WinPeDiskPartitionStyle.Unknown,
        };

        if (style == WinPeDiskPartitionStyle.Raw || rawCount == 0)
        {
            result = new DriveLayoutData(style, 0);
            return true;
        }

        var maxEntriesInBuffer = (buffer.Length - DriveLayoutHeaderSize) / PartitionEntrySize;
        var entriesToInspect = (int)Math.Min(rawCount, (uint)maxEntriesInBuffer);
        var activePartitions = 0;

        for (var i = 0; i < entriesToInspect; i++)
        {
            var entryOffset = DriveLayoutHeaderSize + (i * PartitionEntrySize);
            var partitionLength = BinaryPrimitives.ReadInt64LittleEndian(
                buffer.Slice(entryOffset + PartitionEntryLengthOffset, 8));
            var partitionNumber = BinaryPrimitives.ReadUInt32LittleEndian(
                buffer.Slice(entryOffset + PartitionEntryNumberOffset, 4));

            if (style == WinPeDiskPartitionStyle.Mbr)
            {
                // MBR sempre retorna múltiplos de 4 entradas; slots vazios têm PartitionType == 0 e Length == 0.
                var mbrType = buffer[entryOffset + PartitionEntryMbrTypeOffset];
                if (partitionLength > 0 && mbrType != 0)
                    activePartitions++;
            }
            else if (partitionLength > 0 || partitionNumber > 0)
            {
                activePartitions++;
            }
        }

        result = new DriveLayoutData(style, activePartitions);
        return true;
    }

    public static bool TryParseDiskAttributes(ReadOnlySpan<byte> buffer, out DiskAttributesData result)
    {
        // GET_DISK_ATTRIBUTES: Version (4), Reserved1 (4), Attributes (8).
        if (buffer.Length < 16)
        {
            result = default;
            return false;
        }

        var attributes = BinaryPrimitives.ReadUInt64LittleEndian(buffer.Slice(8, 8));
        result = new DiskAttributesData(
            IsOffline: (attributes & DiskAttributeOffline) != 0,
            IsReadOnly: (attributes & DiskAttributeReadOnly) != 0);
        return true;
    }

    public static bool TryParseVolumeDiskExtents(ReadOnlySpan<byte> buffer, out IReadOnlyList<int> diskNumbers)
    {
        if (buffer.Length < VolumeExtentsHeaderSize)
        {
            diskNumbers = [];
            return false;
        }

        var count = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(0, 4));
        if (count == 0)
        {
            diskNumbers = [];
            return true;
        }

        var requiredBytes = VolumeExtentsHeaderSize + ((long)count * DiskExtentSize);
        if (buffer.Length < requiredBytes)
        {
            diskNumbers = [];
            return false;
        }

        var list = new List<int>((int)count);
        for (var i = 0; i < count; i++)
        {
            var offset = VolumeExtentsHeaderSize + (i * DiskExtentSize);
            var diskNumber = (int)BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(offset, 4));
            if (!list.Contains(diskNumber))
                list.Add(diskNumber);
        }

        list.Sort();
        diskNumbers = list;
        return true;
    }

    public static IReadOnlyList<int> ParsePhysicalDriveNumbers(ReadOnlySpan<char> multiString)
    {
        const string prefix = "PhysicalDrive";
        var numbers = new SortedSet<int>();
        var index = 0;

        while (index < multiString.Length)
        {
            var end = multiString[index..].IndexOf('\0');
            if (end <= 0)
                break;

            var entry = multiString.Slice(index, end);
            index += end + 1;

            if (entry.Length > prefix.Length
                && entry.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && int.TryParse(entry[prefix.Length..], out var number)
                && number >= 0)
            {
                numbers.Add(number);
            }
        }

        return numbers.ToList();
    }

    public static IReadOnlyList<string> ParseDriveRoots(ReadOnlySpan<char> multiString)
    {
        var roots = new List<string>();
        var index = 0;

        while (index < multiString.Length)
        {
            var end = multiString[index..].IndexOf('\0');
            if (end <= 0)
                break;

            var entry = multiString.Slice(index, end).ToString();
            index += end + 1;
            if (!string.IsNullOrWhiteSpace(entry))
                roots.Add(entry);
        }

        return roots;
    }

    private static string? ReadNullTerminatedAscii(ReadOnlySpan<byte> buffer, uint offset)
    {
        if (offset == 0 || offset >= (uint)buffer.Length)
            return null;

        var slice = buffer[(int)offset..];
        var nullIndex = slice.IndexOf((byte)0);
        if (nullIndex >= 0)
            slice = slice[..nullIndex];

        if (slice.IsEmpty)
            return null;

        var raw = Encoding.ASCII.GetString(slice);
        var cleaned = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (!char.IsControl(ch))
                cleaned.Append(ch);
        }

        var trimmed = cleaned.ToString().Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    private static string? CombineModel(string? vendor, string? product)
    {
        if (string.IsNullOrWhiteSpace(vendor))
            return string.IsNullOrWhiteSpace(product) ? null : product.Trim();

        if (string.IsNullOrWhiteSpace(product))
            return vendor.Trim();

        if (product.StartsWith(vendor, StringComparison.OrdinalIgnoreCase))
            return product.Trim();

        return $"{vendor.Trim()} {product.Trim()}";
    }
}
