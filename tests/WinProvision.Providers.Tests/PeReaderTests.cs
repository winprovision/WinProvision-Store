using System.Buffers.Binary;
using System.Text;
using WinProvision.Providers.InstallerPackages.Interop;
using Xunit;

namespace WinProvision.Providers.Tests;

public sealed class PeReaderTests
{
    private static byte[] BuildMinimalPe(
        bool pe32Plus,
        ushort machine,
        string sectionName = ".rsrc",
        byte[]? rsrcData = null,
        byte[]? overlay = null,
        ushort sectionCountOverride = 0)
    {
        const int peOffset = 0x40;
        const int coffSize = 24;
        int optSize = pe32Plus ? 240 : 224;
        int dirOffset = pe32Plus ? 112 : 96;
        int secCount = sectionCountOverride > 0 ? sectionCountOverride : 1;
        int secTableOffset = peOffset + coffSize + optSize;
        int rawPointer = secTableOffset + secCount * 40;
        byte[] rsrc = rsrcData ?? [];
        byte[] tail = overlay ?? [];

        var bytes = new byte[rawPointer + rsrc.Length + tail.Length];
        // DOS header
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0), 0x5A4D);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0x3C), peOffset);
        // COFF header
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(peOffset), 0x00004550);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(peOffset + 4), machine);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(peOffset + 6), (ushort)secCount);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(peOffset + 20), (ushort)optSize);
        // Optional header
        int opt = peOffset + coffSize;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(opt), (ushort)(pe32Plus ? 0x20B : 0x10B));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(opt + dirOffset - 4), 16);
        if (rsrc.Length > 0)
        {
            // Resource directory entry (index 2)
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(opt + dirOffset + 2 * 8), 0x1000);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(opt + dirOffset + 2 * 8 + 4), (uint)rsrc.Length);
        }
        // Section header #0
        int sec = secTableOffset;
        Encoding.ASCII.GetBytes(sectionName.PadRight(8, '\0')[..8]).CopyTo(bytes.AsSpan(sec));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(sec + 8), (uint)rsrc.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(sec + 12), 0x1000);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(sec + 16), (uint)rsrc.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(sec + 20), (uint)rawPointer);

        rsrc.CopyTo(bytes.AsSpan(rawPointer));
        tail.CopyTo(bytes.AsSpan(rawPointer + rsrc.Length));
        return bytes;
    }

    private static byte[] BuildVersionInfoBlock(string productVersion, string fileVersion, params (string Key, string Value)[] entries)
    {
        static byte[] Align4(List<byte> buf)
        {
            while ((buf.Count & 3) != 0)
                buf.Add(0);
            return [.. buf];
        }

        static byte[] MakeBlock(string key, byte[] value, bool isText, params byte[][] children)
        {
            var buf = new List<byte> { 0, 0, 0, 0, 0, 0 };
            buf.AddRange(Encoding.Unicode.GetBytes(key + "\0"));
            Align4(buf);
            buf.AddRange(value);
            Align4(buf);
            foreach (var child in children)
            {
                buf.AddRange(child);
                Align4(buf);
            }
            var arr = buf.ToArray();
            BinaryPrimitives.WriteUInt16LittleEndian(arr.AsSpan(0), (ushort)arr.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(arr.AsSpan(2), (ushort)(isText ? value.Length / 2 : value.Length));
            BinaryPrimitives.WriteUInt16LittleEndian(arr.AsSpan(4), (ushort)(isText ? 1 : 0));
            return arr;
        }

        static (uint High, uint Low) PackVer(string ver)
        {
            var p = ver.Split('.').Select(uint.Parse).ToArray();
            return ((p[0] << 16) | p[1], (p[2] << 16) | p[3]);
        }

        var fixedInfo = new byte[52];
        BinaryPrimitives.WriteUInt32LittleEndian(fixedInfo.AsSpan(0), 0xFEEF04BD);
        var (fh, fl) = PackVer(fileVersion);
        var (ph, pl) = PackVer(productVersion);
        BinaryPrimitives.WriteUInt32LittleEndian(fixedInfo.AsSpan(8), fh);
        BinaryPrimitives.WriteUInt32LittleEndian(fixedInfo.AsSpan(12), fl);
        BinaryPrimitives.WriteUInt32LittleEndian(fixedInfo.AsSpan(16), ph);
        BinaryPrimitives.WriteUInt32LittleEndian(fixedInfo.AsSpan(20), pl);

        var strBlocks = entries
            .Select(e => MakeBlock(e.Key, Encoding.Unicode.GetBytes(e.Value + "\0"), isText: true))
            .ToArray();
        var langTable = MakeBlock("040904B0", [], isText: false, strBlocks);
        var stringFileInfo = MakeBlock("StringFileInfo", [], isText: false, langTable);
        return MakeBlock("VS_VERSION_INFO", fixedInfo, isText: false, stringFileInfo);
    }

    private static byte[] BuildResourceSectionWithVersion(byte[] versionData, uint reportedSize = 0, uint dataRvaOverride = 0)
    {
        // Layout:
        // 0x00: type dir (16 + 8 = 24) -> entry (id=16, off=0x18 | dir)
        // 0x18: name dir (16 + 8 = 24) -> entry (id=1, off=0x30 | dir)
        // 0x30: lang dir (16 + 8 = 24) -> entry (id=1033, off=0x48)
        // 0x48: data entry (16) -> rva=0x1058, size=versionData.Length
        // 0x58: versionData
        const int dataOffset = 0x58;
        var rsrc = new byte[dataOffset + versionData.Length];

        // Type dir
        BinaryPrimitives.WriteUInt16LittleEndian(rsrc.AsSpan(0x00 + 14), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(rsrc.AsSpan(0x10), 16);
        BinaryPrimitives.WriteUInt32LittleEndian(rsrc.AsSpan(0x14), 0x80000018);

        // Name dir
        BinaryPrimitives.WriteUInt16LittleEndian(rsrc.AsSpan(0x18 + 14), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(rsrc.AsSpan(0x28), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(rsrc.AsSpan(0x2C), 0x80000030);

        // Lang dir
        BinaryPrimitives.WriteUInt16LittleEndian(rsrc.AsSpan(0x30 + 14), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(rsrc.AsSpan(0x40), 1033);
        BinaryPrimitives.WriteUInt32LittleEndian(rsrc.AsSpan(0x44), 0x48);

        // Data entry
        uint rva = dataRvaOverride != 0 ? dataRvaOverride : 0x1000 + (uint)dataOffset;
        uint size = reportedSize != 0 ? reportedSize : (uint)versionData.Length;
        BinaryPrimitives.WriteUInt32LittleEndian(rsrc.AsSpan(0x48), rva);
        BinaryPrimitives.WriteUInt32LittleEndian(rsrc.AsSpan(0x4C), size);

        versionData.CopyTo(rsrc.AsSpan(dataOffset));
        return rsrc;
    }

    [Fact]
    public void ReadsMinimalPe32AndPe32PlusWithOverlay()
    {
        var overlay = Encoding.ASCII.GetBytes("OVERLAY-DATA");
        var pe32 = BuildMinimalPe(pe32Plus: false, PeReader.MachineI386, ".text", [], overlay);
        var info32 = PeReader.Read(new MemoryStream(pe32));
        Assert.Equal(PeReader.MachineI386, info32.Machine);
        Assert.Equal([".text"], info32.Sections);
        Assert.Equal(overlay, info32.OverlayHead);

        var pe64 = BuildMinimalPe(pe32Plus: true, PeReader.MachineAmd64, ".rdata", [], overlay);
        var info64 = PeReader.Read(new MemoryStream(pe64));
        Assert.Equal(PeReader.MachineAmd64, info64.Machine);
        Assert.Equal([".rdata"], info64.Sections);
        Assert.Equal(overlay, info64.OverlayHead);
    }

    [Fact]
    public void ReadsValidVersionResourceWithStringsAndFixedVersion()
    {
        var versionData = BuildVersionInfoBlock("2.3.4.5", "1.2.3.4",
            ("CompanyName", "Contoso"),
            ("ProductName", "SampleApp"));
        var rsrc = BuildResourceSectionWithVersion(versionData);
        var pe = BuildMinimalPe(pe32Plus: true, PeReader.MachineAmd64, ".rsrc", rsrc);

        var info = PeReader.Read(new MemoryStream(pe));
        Assert.Equal("2.3.4.5", info.FixedProductVersion);
        Assert.Equal("1.2.3.4", info.FixedFileVersion);
        Assert.Equal("Contoso", info.Text("CompanyName"));
        Assert.Equal("SampleApp", info.Text("ProductName"));
    }

    [Fact]
    public void RejectsEmptyMissingMzMissingPeAndTooManySections()
    {
        Assert.Throws<InvalidDataException>(() => PeReader.Read(new MemoryStream([])));

        var noMz = BuildMinimalPe(true, PeReader.MachineAmd64);
        noMz[0] = 0;
        Assert.Throws<InvalidDataException>(() => PeReader.Read(new MemoryStream(noMz)));

        var noPe = BuildMinimalPe(true, PeReader.MachineAmd64);
        noPe[0x40] = 0;
        Assert.Throws<InvalidDataException>(() => PeReader.Read(new MemoryStream(noPe)));

        var tooMany = BuildMinimalPe(true, PeReader.MachineAmd64, sectionCountOverride: 97);
        Assert.Throws<InvalidDataException>(() => PeReader.Read(new MemoryStream(tooMany)));
    }

    [Fact]
    public void RejectsTruncationInHeaderAndSectionTableAndHandlesTruncatedSectionBody()
    {
        var valid = BuildMinimalPe(true, PeReader.MachineAmd64, ".text", [1, 2, 3, 4]);
        // Cabeçalho DOS (64) + cabeçalho PE (24) + opcional PE32+ (240) + 1 entrada de seção (40) = 368 bytes.
        const int sectionBodyStart = 0x40 + 24 + 240 + 40;
        Assert.Equal(sectionBodyStart + 4, valid.Length);

        foreach (int len in new[] { 0, 10, 63, 64, 80, 100, 320, sectionBodyStart - 1 })
            Assert.Throws<InvalidDataException>(() => PeReader.Read(new MemoryStream(valid[..len])));

        // Com a tabela de seções completa e o corpo truncado, PeReader limita imageEnd ao tamanho real do arquivo.
        var info = PeReader.Read(new MemoryStream(valid[..(valid.Length - 1)]));
        Assert.Equal(PeReader.MachineAmd64, info.Machine);
        Assert.Equal([".text"], info.Sections);
        Assert.Empty(info.OverlayHead);
    }

    [Fact]
    public void RejectsUintMaxOffsetResourceOutsideFileAndResourceOver4Mb()
    {
        var uintMax = BuildMinimalPe(true, PeReader.MachineAmd64);
        BinaryPrimitives.WriteUInt32LittleEndian(uintMax.AsSpan(0x3C), uint.MaxValue);
        Assert.Throws<InvalidDataException>(() => PeReader.Read(new MemoryStream(uintMax)));

        var version = BuildVersionInfoBlock("1.0.0.0", "1.0.0.0");
        var outside = BuildMinimalPe(true, PeReader.MachineAmd64, ".rsrc",
            BuildResourceSectionWithVersion(version, dataRvaOverride: 0xFFFF0000));
        Assert.Throws<InvalidDataException>(() => PeReader.Read(new MemoryStream(outside)));

        var tooBig = BuildMinimalPe(true, PeReader.MachineAmd64, ".rsrc",
            BuildResourceSectionWithVersion(version, reportedSize: 5 * 1024 * 1024));
        Assert.Throws<InvalidDataException>(() => PeReader.Read(new MemoryStream(tooBig)));
    }

    [Fact]
    public void SelfReferencingResourceDirectoryTerminatesSafely()
    {
        // Diretório tipo aponta para offset 0 (ele mesmo) em todos os níveis; o orçamento MaxResourceEntries (4096) evita loop infinito.
        var rsrc = new byte[24];
        BinaryPrimitives.WriteUInt16LittleEndian(rsrc.AsSpan(14), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(rsrc.AsSpan(16), 16);
        BinaryPrimitives.WriteUInt32LittleEndian(rsrc.AsSpan(20), 0x80000000);
        var pe = BuildMinimalPe(true, PeReader.MachineAmd64, ".rsrc", rsrc);

        var info = PeReader.Read(new MemoryStream(pe));
        Assert.Empty(info.Strings);
    }

    [Fact]
    public void ParseVersionInfoHandlesZeroLargerAndTruncatedBlocks()
    {
        var zero = new byte[16];
        Assert.Empty(PeReader.ParseVersionInfo(zero).Strings);

        var larger = new byte[16];
        BinaryPrimitives.WriteUInt16LittleEndian(larger.AsSpan(0), 200);
        Assert.Empty(PeReader.ParseVersionInfo(larger).Strings);

        var valid = BuildVersionInfoBlock("1.0.0.0", "1.0.0.0", ("ProductName", "X"));
        var truncated = valid[..(valid.Length / 2)];
        Assert.Empty(PeReader.ParseVersionInfo(truncated).Strings);
    }

    [Fact]
    public void FuzzScan2000MutationsOnlyThrowsInvalidDataException()
    {
        var version = BuildVersionInfoBlock("1.2.3.4", "1.2.3.4", ("CompanyName", "Acme"));
        var seedPe = BuildMinimalPe(true, PeReader.MachineAmd64, ".rsrc", BuildResourceSectionWithVersion(version));
        var rng = new Random(20260401);

        for (int i = 0; i < 2000; i++)
        {
            var mutated = (byte[])seedPe.Clone();
            int changes = rng.Next(1, 5);
            for (int c = 0; c < changes; c++)
                mutated[rng.Next(mutated.Length)] = (byte)rng.Next(256);

            try
            {
                _ = PeReader.Read(new MemoryStream(mutated));
            }
            catch (InvalidDataException)
            {
                // única exceção aceita
            }
        }
    }
}
