using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Arquivo incluído na raiz de uma imagem ISO 9660 + Joliet gerada por <see cref="UnattendIsoWriter"/>.</summary>
public sealed record UnattendIsoFile(string FileName, byte[] Content);

/// <summary>
/// Gera um ISO 9660 + Joliet com um ou mais arquivos na raiz, sem dependências.
/// Setores: 16 PVD, 17 Joliet, 18 terminador, 19-22 tabelas de caminho, 23-24 diretórios raiz, 25+ dados.
/// </summary>
/// <remarks>
/// Escopo intencional: uma ISO leve, com raiz plana (sem subpastas), para <c>autounattend.xml</c> e <c>pe.cmd</c>,
/// limitada a <see cref="UnattendXmlImporter.MaximumBytes"/> (5 MB) no total. Pacotes maiores ou com pastas
/// (perfil, assets, MSI, drivers) usam <see cref="UnattendMediaBundleBuilder"/>.
/// </remarks>
public static class UnattendIsoWriter
{
    private const int Sector = 2048;
    private const int PathTables = 19;
    private const int PrimaryRoot = 23;
    private const int JolietRoot = 24;
    private const int Data = 25;

    public const string VolumeLabel = "UNATTEND";
    public const string ExternalPeScriptFileName = "pe.cmd";

    public static byte[] Build(UnattendPlan plan, DateTimeOffset? timestamp = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.DiskAndPe.PeMode is UnattendPeMode.GeneratedScript or UnattendPeMode.CustomScript)
        {
            var xmlBytes = UnattendXmlBuilder.BuildBytes(plan, new UnattendWinPeBuildOptions(ExternalPeScriptFileName));
            var peBytes = UnattendWinPeScriptBuilder.BuildScriptBytes(plan);
            return Build(
            [
                new(plan.OutputOptions.FileName, xmlBytes),
                new(ExternalPeScriptFileName, peBytes),
            ], timestamp);
        }

        return Build(plan.OutputOptions.FileName, UnattendXmlBuilder.BuildBytes(plan), timestamp);
    }

    public static byte[] Build(string fileName, ReadOnlySpan<byte> content, DateTimeOffset? timestamp = null) =>
        Build([new(fileName, content.ToArray())], timestamp);

    public static byte[] Build(IReadOnlyList<UnattendIsoFile> files, DateTimeOffset? timestamp = null)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (files.Count == 0)
            throw new ArgumentException("At least one file is required.", nameof(files));

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long totalBytes = 0;
        var entries = new List<Entry>(files.Count);
        var nextSector = Data;

        foreach (var file in files)
        {
            if (file.FileName.Length is 0 or > 30 || !file.FileName.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_'))
                throw new ArgumentException("Use up to 30 ASCII letters, digits, '.' or '_'.", nameof(files));
            if (!seen.Add(file.FileName))
                throw new ArgumentException($"Duplicate file name '{file.FileName}'.", nameof(files));
            totalBytes += file.Content.Length;
            if (totalBytes > UnattendXmlImporter.MaximumBytes)
                throw new ArgumentException("The files are too large.", nameof(files));

            var sectorCount = Math.Max(1, (file.Content.Length + Sector - 1) / Sector);
            entries.Add(new Entry(
                file.FileName,
                file.Content,
                nextSector,
                Encoding.ASCII.GetBytes(file.FileName.ToUpperInvariant() + ";1"),
                Encoding.BigEndianUnicode.GetBytes(file.FileName + ";1")));
            nextSector += sectorCount;
        }

        var when = (timestamp ?? DateTimeOffset.UtcNow).UtcDateTime;
        var sectors = nextSector;
        var image = new byte[sectors * Sector];

        foreach (var entry in entries)
            entry.Content.CopyTo(image.AsSpan(entry.Location * Sector));

        VolumeDescriptor(image.AsSpan(16 * Sector, Sector), joliet: false, sectors, when);
        VolumeDescriptor(image.AsSpan(17 * Sector, Sector), joliet: true, sectors, when);
        var terminator = image.AsSpan(18 * Sector);
        terminator[0] = 255;
        "CD001"u8.CopyTo(terminator[1..]);
        terminator[6] = 1;

        for (var i = 0; i < 4; i++)
        {
            var table = image.AsSpan((PathTables + i) * Sector);
            var root = i < 2 ? PrimaryRoot : JolietRoot;
            table[0] = 1;
            if (i % 2 == 0)
            {
                BinaryPrimitives.WriteInt32LittleEndian(table[2..], root);
                BinaryPrimitives.WriteInt16LittleEndian(table[6..], 1);
            }
            else
            {
                BinaryPrimitives.WriteInt32BigEndian(table[2..], root);
                BinaryPrimitives.WriteInt16BigEndian(table[6..], 1);
            }
        }

        var primarySorted = entries.OrderBy(e => e.PrimaryId, ByteSpanComparer.Instance).ToList();
        var jolietSorted = entries.OrderBy(e => e.JolietId, ByteSpanComparer.Instance).ToList();

        Root(image.AsSpan(PrimaryRoot * Sector, Sector), PrimaryRoot, primarySorted, joliet: false, when);
        Root(image.AsSpan(JolietRoot * Sector, Sector), JolietRoot, jolietSorted, joliet: true, when);
        return image;
    }

    private sealed record Entry(string FileName, byte[] Content, int Location, byte[] PrimaryId, byte[] JolietId);

    private sealed class ByteSpanComparer : IComparer<byte[]>
    {
        public static readonly ByteSpanComparer Instance = new();
        public int Compare(byte[]? x, byte[]? y) => x.AsSpan().SequenceCompareTo(y);
    }

    private static void Root(Span<byte> sector, int location, List<Entry> entries, bool joliet, DateTime when)
    {
        var offset = Record(sector, location, Sector, directory: true, [0], when);
        offset += Record(sector[offset..], location, Sector, directory: true, [1], when);
        foreach (var entry in entries)
        {
            var id = joliet ? entry.JolietId : entry.PrimaryId;
            var size = RecordSize(id.Length);
            if (offset + size > Sector)
                throw new ArgumentException("Too many files for a single ISO root directory sector.");
            offset += Record(sector[offset..], entry.Location, entry.Content.Length, directory: false, id, when);
        }
    }

    private static int RecordSize(int idLength) => 33 + idLength + (idLength % 2 == 0 ? 1 : 0);

    private static int Record(Span<byte> target, int extent, int length, bool directory, ReadOnlySpan<byte> id, DateTime when)
    {
        var size = RecordSize(id.Length);
        target[0] = (byte)size;
        Both32(target[2..], extent);
        Both32(target[10..], length);
        target[18] = (byte)(when.Year - 1900);
        target[19] = (byte)when.Month;
        target[20] = (byte)when.Day;
        target[21] = (byte)when.Hour;
        target[22] = (byte)when.Minute;
        target[23] = (byte)when.Second;
        target[25] = (byte)(directory ? 2 : 0);
        Both16(target[28..], 1);
        target[32] = (byte)id.Length;
        id.CopyTo(target[33..]);
        return size;
    }

    private static void VolumeDescriptor(Span<byte> sector, bool joliet, int sectors, DateTime when)
    {
        sector[0] = (byte)(joliet ? 2 : 1);
        "CD001"u8.CopyTo(sector[1..]);
        sector[6] = 1;

        Text(sector.Slice(8, 32), "", joliet);
        Text(sector.Slice(40, 32), VolumeLabel, joliet);
        Both32(sector[80..], sectors);
        if (joliet)
            "%/E"u8.CopyTo(sector[88..]);
        Both16(sector[120..], 1);
        Both16(sector[124..], 1);
        Both16(sector[128..], Sector);
        Both32(sector[132..], 10);
        BinaryPrimitives.WriteInt32LittleEndian(sector[140..], PathTables + (joliet ? 2 : 0));
        BinaryPrimitives.WriteInt32BigEndian(sector[148..], PathTables + (joliet ? 3 : 1));
        Record(sector[156..], joliet ? JolietRoot : PrimaryRoot, Sector, directory: true, [0], when);

        Text(sector.Slice(190, 128), "", joliet);
        Text(sector.Slice(318, 128), "", joliet);
        Text(sector.Slice(446, 128), "", joliet);
        Text(sector.Slice(574, 128), "WINPROVISION", joliet);
        Text(sector.Slice(702, 37), "", joliet);
        Text(sector.Slice(739, 37), "", joliet);
        Text(sector.Slice(776, 37), "", joliet);

        var date = Encoding.ASCII.GetBytes(when.ToString("yyyyMMddHHmmss'00'", CultureInfo.InvariantCulture));
        date.CopyTo(sector[813..]);
        date.CopyTo(sector[830..]);
        "0000000000000000"u8.CopyTo(sector[847..]);
        date.CopyTo(sector[864..]);
        sector[881] = 1;
    }

    private static void Text(Span<byte> field, string value, bool joliet)
    {
        if (!joliet)
        {
            field.Fill((byte)' ');
            Encoding.ASCII.GetBytes(value, field);
            return;
        }

        for (var i = 0; i + 1 < field.Length; i += 2)
        {
            field[i] = 0;
            field[i + 1] = (byte)(i / 2 < value.Length ? value[i / 2] : ' ');
        }
    }

    private static void Both32(Span<byte> target, int value)
    {
        BinaryPrimitives.WriteInt32LittleEndian(target, value);
        BinaryPrimitives.WriteInt32BigEndian(target[4..], value);
    }

    private static void Both16(Span<byte> target, int value)
    {
        BinaryPrimitives.WriteInt16LittleEndian(target, (short)value);
        BinaryPrimitives.WriteInt16BigEndian(target[2..], (short)value);
    }
}
