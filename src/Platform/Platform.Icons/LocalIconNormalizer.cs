using System.Buffers;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace WinProvision.Platform.Icons;

/// <summary>
/// Normalização de ícones locais para PNG RGBA quadrado (128×128 por padrão), sem dependências externas e 100%
/// compatível com NativeAOT. Remove margens transparentes excessivas para tamanho visual uniforme e codifica PNG com
/// compressão lossless (<see cref="ZLibStream"/>).
/// </summary>
public static class LocalIconNormalizer
{
    public const int DefaultSize = 128;

    /// <summary>Margem respiratória preservada após recorte de transparência (~4%).</summary>
    private const float PaddingRatio = 0.04f;

    /// <summary>Limiar mínimo de alfa para considerar um pixel visível no recorte.</summary>
    private const byte AlphaThreshold = 10;

    /// <summary>
    /// Normaliza um buffer RGBA (straight alpha) para um quadrado <paramref name="targetSize"/>×<paramref name="targetSize"/>
    /// com recorte seguro de bordas transparentes, proporção preservada e reamostragem bilinear.
    /// </summary>
    public static byte[] NormalizeRgba(ReadOnlySpan<byte> rgba, int width, int height, int targetSize = DefaultSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(targetSize);
        if (rgba.Length < width * height * 4)
            throw new ArgumentException("Buffer RGBA menor do que o esperado para as dimensões informadas.", nameof(rgba));

        var (minX, minY, cropW, cropH) = FindVisibleBounds(rgba, width, height);

        var output = new byte[targetSize * targetSize * 4];
        var usable = Math.Max(1, targetSize * (1f - 2f * PaddingRatio));
        var scale = Math.Min(usable / cropW, usable / cropH);
        var drawW = Math.Max(1f, cropW * scale);
        var drawH = Math.Max(1f, cropH * scale);
        var offsetX = (targetSize - drawW) * 0.5f;
        var offsetY = (targetSize - drawH) * 0.5f;

        var startX = Math.Clamp((int)MathF.Floor(offsetX), 0, targetSize);
        var endX = Math.Clamp((int)MathF.Ceiling(offsetX + drawW), 0, targetSize);
        var startY = Math.Clamp((int)MathF.Floor(offsetY), 0, targetSize);
        var endY = Math.Clamp((int)MathF.Ceiling(offsetY + drawH), 0, targetSize);

        for (var y = startY; y < endY; y++)
        {
            var srcY = minY + ((y + 0.5f - offsetY) / drawH) * cropH - 0.5f;
            srcY = Math.Clamp(srcY, minY, minY + cropH - 1f);
            var y0 = (int)MathF.Floor(srcY);
            var y1 = Math.Min(y0 + 1, height - 1);
            var fy = srcY - y0;

            for (var x = startX; x < endX; x++)
            {
                var srcX = minX + ((x + 0.5f - offsetX) / drawW) * cropW - 0.5f;
                srcX = Math.Clamp(srcX, minX, minX + cropW - 1f);
                var x0 = (int)MathF.Floor(srcX);
                var x1 = Math.Min(x0 + 1, width - 1);
                var fx = srcX - x0;

                SampleBilinearPremultiplied(rgba, width, x0, y0, x1, y1, fx, fy,
                    out var r, out var g, out var b, out var a);

                var dst = (y * targetSize + x) * 4;
                output[dst] = r;
                output[dst + 1] = g;
                output[dst + 2] = b;
                output[dst + 3] = a;
            }
        }

        return output;
    }

    /// <summary>Converte BGRA pré-multiplicado (formato retornado por <c>HBITMAP</c> 32-bit no Windows) para RGBA straight alpha.</summary>
    public static byte[] BgraPremultipliedToRgba(ReadOnlySpan<byte> bgra, int pixelCount)
    {
        var rgba = new byte[pixelCount * 4];
        for (var i = 0; i < pixelCount; i++)
        {
            var idx = i * 4;
            var b = bgra[idx];
            var g = bgra[idx + 1];
            var r = bgra[idx + 2];
            var a = bgra[idx + 3];

            if (a == 0)
            {
                rgba[idx] = 0;
                rgba[idx + 1] = 0;
                rgba[idx + 2] = 0;
                rgba[idx + 3] = 0;
            }
            else if (a == 255)
            {
                rgba[idx] = r;
                rgba[idx + 1] = g;
                rgba[idx + 2] = b;
                rgba[idx + 3] = 255;
            }
            else
            {
                rgba[idx] = (byte)Math.Clamp((r * 255 + a / 2) / a, 0, 255);
                rgba[idx + 1] = (byte)Math.Clamp((g * 255 + a / 2) / a, 0, 255);
                rgba[idx + 2] = (byte)Math.Clamp((b * 255 + a / 2) / a, 0, 255);
                rgba[idx + 3] = a;
            }
        }

        return rgba;
    }

    /// <summary>
    /// Codifica um buffer RGBA straight-alpha em PNG 32-bit lossless com filtro Sub/None leve e compressão zlib.
    /// </summary>
    public static byte[] EncodePng(ReadOnlySpan<byte> rgba, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var stride = width * 4;
        if (rgba.Length < stride * height)
            throw new ArgumentException("Buffer RGBA menor do que o esperado.", nameof(rgba));

        using var output = new MemoryStream(capacity: Math.Max(1024, (stride * height) / 4));
        // Assinatura PNG (8 bytes).
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        // IHDR: width, height, bitDepth=8, colorType=6 (RGBA), compression=0, filter=0, interlace=0.
        Span<byte> ihdr = stackalloc byte[13];
        WriteBigEndianInt32(ihdr[..4], width);
        WriteBigEndianInt32(ihdr[4..8], height);
        ihdr[8] = 8;
        ihdr[9] = 6;
        ihdr[10] = 0;
        ihdr[11] = 0;
        ihdr[12] = 0;
        WriteChunk(output, "IHDR"u8, ihdr);

        // IDAT: linhas com byte de filtro 0 (None) comprimidas com ZLibStream.
        byte[] compressed;
        using (var idatBuffer = new MemoryStream())
        {
            using (var zlib = new ZLibStream(idatBuffer, CompressionLevel.Optimal, leaveOpen: true))
            {
                var rowBuffer = ArrayPool<byte>.Shared.Rent(stride + 1);
                try
                {
                    rowBuffer[0] = 0;
                    for (var y = 0; y < height; y++)
                    {
                        rgba.Slice(y * stride, stride).CopyTo(rowBuffer.AsSpan(1, stride));
                        zlib.Write(rowBuffer, 0, stride + 1);
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(rowBuffer);
                }
            }

            compressed = idatBuffer.ToArray();
        }

        WriteChunk(output, "IDAT"u8, compressed);
        WriteChunk(output, "IEND"u8, []);
        return output.ToArray();
    }

    /// <summary>
    /// Retorna os bytes do maior quadro PNG embutido em um arquivo <c>.ico</c>, se houver.
    /// Evita acionar APIs gráficas quando o ícone já contém um PNG em alta resolução (ex.: 256×256).
    /// </summary>
    public static byte[]? TryExtractBestPngFromIco(ReadOnlySpan<byte> icoBytes)
    {
        if (icoBytes.Length < 6)
            return null;

        var reserved = MemoryMarshal.Read<ushort>(icoBytes[..2]);
        var type = MemoryMarshal.Read<ushort>(icoBytes[2..4]);
        var count = MemoryMarshal.Read<ushort>(icoBytes[4..6]);
        if (reserved != 0 || type != 1 || count == 0 || icoBytes.Length < 6 + count * 16)
            return null;

        ReadOnlySpan<byte> pngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        var bestScore = -1;
        var bestOffset = 0;
        var bestSize = 0;

        for (var i = 0; i < count; i++)
        {
            var entry = icoBytes.Slice(6 + i * 16, 16);
            var width = entry[0] == 0 ? 256 : entry[0];
            var height = entry[1] == 0 ? 256 : entry[1];
            var size = MemoryMarshal.Read<int>(entry[8..12]);
            var offset = MemoryMarshal.Read<int>(entry[12..16]);

            if (size < 8 || offset < 0 || offset + size > icoBytes.Length)
                continue;

            var payload = icoBytes.Slice(offset, size);
            if (!payload[..8].SequenceEqual(pngSignature))
                continue;

            var score = Math.Max(width, height);
            if (score > bestScore)
            {
                bestScore = score;
                bestOffset = offset;
                bestSize = size;
            }
        }

        return bestScore >= 96 ? icoBytes.Slice(bestOffset, bestSize).ToArray() : null;
    }

    private static (int MinX, int MinY, int CropW, int CropH) FindVisibleBounds(ReadOnlySpan<byte> rgba, int width, int height)
    {
        var minX = width;
        var minY = height;
        var maxX = -1;
        var maxY = -1;

        for (var y = 0; y < height; y++)
        {
            var rowStart = y * width * 4;
            for (var x = 0; x < width; x++)
            {
                if (rgba[rowStart + x * 4 + 3] > AlphaThreshold)
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }

        if (maxX < minX || maxY < minY)
            return (0, 0, width, height);

        return (minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    private static void SampleBilinearPremultiplied(
        ReadOnlySpan<byte> rgba,
        int width,
        int x0, int y0, int x1, int y1,
        float fx, float fy,
        out byte outR, out byte outG, out byte outB, out byte outA)
    {
        var w00 = (1f - fx) * (1f - fy);
        var w10 = fx * (1f - fy);
        var w01 = (1f - fx) * fy;
        var w11 = fx * fy;

        var i00 = (y0 * width + x0) * 4;
        var i10 = (y0 * width + x1) * 4;
        var i01 = (y1 * width + x0) * 4;
        var i11 = (y1 * width + x1) * 4;

        var a00 = rgba[i00 + 3] / 255f;
        var a10 = rgba[i10 + 3] / 255f;
        var a01 = rgba[i01 + 3] / 255f;
        var a11 = rgba[i11 + 3] / 255f;

        var a = w00 * a00 + w10 * a10 + w01 * a01 + w11 * a11;
        if (a <= 1e-4f)
        {
            outR = outG = outB = outA = 0;
            return;
        }

        var r = (w00 * rgba[i00] * a00 + w10 * rgba[i10] * a10 + w01 * rgba[i01] * a01 + w11 * rgba[i11] * a11) / a;
        var g = (w00 * rgba[i00 + 1] * a00 + w10 * rgba[i10 + 1] * a10 + w01 * rgba[i01 + 1] * a01 + w11 * rgba[i11 + 1] * a11) / a;
        var b = (w00 * rgba[i00 + 2] * a00 + w10 * rgba[i10 + 2] * a10 + w01 * rgba[i01 + 2] * a01 + w11 * rgba[i11 + 2] * a11) / a;

        outR = (byte)Math.Clamp(MathF.Round(r), 0, 255);
        outG = (byte)Math.Clamp(MathF.Round(g), 0, 255);
        outB = (byte)Math.Clamp(MathF.Round(b), 0, 255);
        outA = (byte)Math.Clamp(MathF.Round(a * 255f), 0, 255);
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> length = stackalloc byte[4];
        WriteBigEndianInt32(length, data.Length);
        output.Write(length);
        output.Write(type);
        if (!data.IsEmpty)
            output.Write(data);

        var crc = ComputeCrc32(type, data);
        Span<byte> crcBytes = stackalloc byte[4];
        WriteBigEndianUInt32(crcBytes, crc);
        output.Write(crcBytes);
    }

    private static void WriteBigEndianInt32(Span<byte> dest, int value) =>
        WriteBigEndianUInt32(dest, unchecked((uint)value));

    private static void WriteBigEndianUInt32(Span<byte> dest, uint value)
    {
        dest[0] = (byte)(value >> 24);
        dest[1] = (byte)(value >> 16);
        dest[2] = (byte)(value >> 8);
        dest[3] = (byte)value;
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        crc = UpdateCrc32(crc, type);
        crc = UpdateCrc32(crc, data);
        return crc ^ 0xFFFFFFFFu;
    }

    private static uint UpdateCrc32(uint crc, ReadOnlySpan<byte> bytes)
    {
        var table = CrcTable;
        foreach (var b in bytes)
            crc = table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[i] = c;
        }
        return table;
    }
}
