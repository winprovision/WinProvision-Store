using System.Buffers.Binary;
using WinProvision.Platform.Icons;
using Xunit;

namespace WinProvision.Platform.Tests;

public sealed class LocalIconNormalizerTests
{
    [Fact]
    public void NormalizeRgba_recorta_borda_transparente_e_centraliza_em_128x128()
    {
        const int srcSize = 64;
        var rgba = new byte[srcSize * srcSize * 4];
        // Desenha um quadrado opaco pequeno no centro (16..47).
        for (var y = 16; y < 48; y++)
        {
            for (var x = 16; x < 48; x++)
            {
                var idx = (y * srcSize + x) * 4;
                rgba[idx] = 0;
                rgba[idx + 1] = 180;
                rgba[idx + 2] = 255;
                rgba[idx + 3] = 255;
            }
        }

        var normalized = LocalIconNormalizer.NormalizeRgba(rgba, srcSize, srcSize, 128);
        Assert.Equal(128 * 128 * 4, normalized.Length);

        // O centro deve estar preenchido.
        var centerIdx = (64 * 128 + 64) * 4;
        Assert.Equal(255, normalized[centerIdx + 3]);
        Assert.Equal(255, normalized[centerIdx + 2]);

        // As bordas externas (margem respiratória ~4%) devem permanecer transparentes.
        Assert.Equal(0, normalized[3]);
    }

    [Fact]
    public void EncodePng_gera_cabecalho_png_valido_com_dimensoes_corretas()
    {
        var rgba = new byte[32 * 32 * 4];
        for (var i = 0; i < 32 * 32; i++)
        {
            rgba[i * 4] = 255;
            rgba[i * 4 + 3] = 255;
        }

        var png = LocalIconNormalizer.EncodePng(rgba, 32, 32);

        ReadOnlySpan<byte> signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        Assert.True(png.AsSpan(0, 8).SequenceEqual(signature));
        Assert.Equal("IHDR"u8.ToArray(), png[12..16]);
        Assert.Equal(32, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4)));
        Assert.Equal(32, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4)));
        Assert.Equal(8, png[24]);
        Assert.Equal(6, png[25]); // RGBA
        Assert.Equal("IEND"u8.ToArray(), png[^8..^4]);
    }

    [Fact]
    public void TryExtractBestPngFromIco_extrai_maior_png_acima_de_96px()
    {
        var fakePng = new byte[12];
        byte[] sig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        sig.CopyTo(fakePng, 0);

        // Cabeçalho ICO (6 bytes) + 1 entrada (16 bytes) + payload PNG.
        var ico = new byte[6 + 16 + fakePng.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(ico.AsSpan(2, 2), 1); // type = icon
        BinaryPrimitives.WriteUInt16LittleEndian(ico.AsSpan(4, 2), 1); // count = 1
        ico[6] = 0; // 0 significa 256px
        ico[7] = 0;
        BinaryPrimitives.WriteInt32LittleEndian(ico.AsSpan(14, 4), fakePng.Length);
        BinaryPrimitives.WriteInt32LittleEndian(ico.AsSpan(18, 4), 22);
        fakePng.CopyTo(ico, 22);

        var extracted = LocalIconNormalizer.TryExtractBestPngFromIco(ico);
        Assert.NotNull(extracted);
        Assert.Equal(fakePng, extracted);
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\App\\app.exe\",0", "C:\\Program Files\\App\\app.exe", 0)]
    [InlineData("\"C:\\Program Files\\App\\app.exe\",-102", "C:\\Program Files\\App\\app.exe", -102)]
    [InlineData("C:\\App\\app.ico", "C:\\App\\app.ico", 0)]
    [InlineData("C:\\App\\app.exe, 3", "C:\\App\\app.exe", 3)]
    public void ParseDisplayIcon_interpreta_caminho_e_indice(string raw, string expectedPath, int expectedIndex)
    {
        var (path, index) = LocalIconCollector.ParseDisplayIcon(raw);
        Assert.Equal(expectedPath, path);
        Assert.Equal(expectedIndex, index);
    }
}
