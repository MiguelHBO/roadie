using System.Buffers.Binary;

namespace Roadie.Core.Formats;

/// <summary>
/// Capa do Rock Band no Xbox 360 (*_keep.png_xbox): cabeçalho HMX de 32 bytes + textura DXT1/DXT5
/// com bytes trocados em pares (big-endian do Xbox).
/// Cabeçalho: [0]=1, [1]=bits por pixel (4=DXT1, 8=DXT5), [2..5]=formato (0x08=DXT1, 0x18=DXT5),
/// [6]=mipmaps, [7..8]=largura, [9..10]=altura, [11..12]=bytes por linha (little-endian).
/// </summary>
public static class XboxTexture
{
    public const int HeaderSize = 32;

    public sealed record Image(int Width, int Height, byte[] Rgba);

    public static Image Decode(ReadOnlySpan<byte> file, bool byteSwapped = true)
    {
        if (file.Length < HeaderSize) throw new InvalidDataException("Textura muito pequena");
        int bpp = file[1];
        int format = BinaryPrimitives.ReadInt32LittleEndian(file[2..]);
        int width = BinaryPrimitives.ReadUInt16LittleEndian(file[7..]);
        int height = BinaryPrimitives.ReadUInt16LittleEndian(file[9..]);
        if (width is <= 0 or > 4096 || height is <= 0 or > 4096)
            throw new InvalidDataException($"Dimensões inválidas: {width}x{height}");

        bool dxt5 = format == 0x18 || bpp == 8;
        bool dxt1 = format == 0x08 || bpp == 4;
        if (!dxt1 && !dxt5) throw new InvalidDataException($"Formato de textura não suportado: 0x{format:X}");

        int blockSize = dxt5 ? 16 : 8;
        int blocksX = Math.Max(1, (width + 3) / 4);
        int blocksY = Math.Max(1, (height + 3) / 4);
        int needed = blocksX * blocksY * blockSize;
        var data = file[HeaderSize..];
        if (data.Length < needed) throw new InvalidDataException("Textura truncada");

        var blocks = data[..needed].ToArray();
        if (byteSwapped)
        {
            for (int i = 0; i + 1 < blocks.Length; i += 2)
            {
                (blocks[i], blocks[i + 1]) = (blocks[i + 1], blocks[i]);
            }
        }

        var rgba = new byte[width * height * 4];
        Span<uint> colors = stackalloc uint[4];
        Span<byte> alphas = stackalloc byte[8];
        for (int by = 0; by < blocksY; by++)
        {
            for (int bx = 0; bx < blocksX; bx++)
            {
                var block = blocks.AsSpan((by * blocksX + bx) * blockSize, blockSize);
                ulong alphaBits = 0;
                if (dxt5)
                {
                    alphas[0] = block[0];
                    alphas[1] = block[1];
                    if (alphas[0] > alphas[1])
                    {
                        for (int i = 1; i <= 6; i++) alphas[i + 1] = (byte)(((7 - i) * alphas[0] + i * alphas[1]) / 7);
                    }
                    else
                    {
                        for (int i = 1; i <= 4; i++) alphas[i + 1] = (byte)(((5 - i) * alphas[0] + i * alphas[1]) / 5);
                        alphas[6] = 0;
                        alphas[7] = 255;
                    }
                    for (int i = 0; i < 6; i++) alphaBits |= (ulong)block[2 + i] << (8 * i);
                    block = block[8..];
                }

                ushort c0 = BinaryPrimitives.ReadUInt16LittleEndian(block);
                ushort c1 = BinaryPrimitives.ReadUInt16LittleEndian(block[2..]);
                colors[0] = Rgb565(c0);
                colors[1] = Rgb565(c1);
                if (c0 > c1 || dxt5)
                {
                    colors[2] = Mix(colors[0], colors[1], 2, 1, 3);
                    colors[3] = Mix(colors[0], colors[1], 1, 2, 3);
                }
                else
                {
                    colors[2] = Mix(colors[0], colors[1], 1, 1, 2);
                    colors[3] = 0; // transparente
                }
                uint indices = BinaryPrimitives.ReadUInt32LittleEndian(block[4..]);

                for (int py = 0; py < 4; py++)
                {
                    for (int px = 0; px < 4; px++)
                    {
                        int x = bx * 4 + px, y = by * 4 + py;
                        if (x >= width || y >= height) continue;
                        int pixel = py * 4 + px;
                        uint color = colors[(int)((indices >> (2 * pixel)) & 3)];
                        int o = (y * width + x) * 4;
                        rgba[o] = (byte)(color >> 16);
                        rgba[o + 1] = (byte)(color >> 8);
                        rgba[o + 2] = (byte)color;
                        rgba[o + 3] = dxt5
                            ? alphas[(int)((alphaBits >> (3 * pixel)) & 7)]
                            : (byte)(color >> 24);
                    }
                }
            }
        }
        return new Image(width, height, rgba);
    }

    /// <summary>Converte o .png_xbox em um PNG comum.</summary>
    public static byte[] ToPng(ReadOnlySpan<byte> file)
    {
        var image = Decode(file);
        return PngWriter.Encode(image.Width, image.Height, image.Rgba);
    }

    // ARGB com alfa opaco.
    private static uint Rgb565(ushort c)
    {
        uint r = (uint)((c >> 11) & 0x1F), g = (uint)((c >> 5) & 0x3F), b = (uint)(c & 0x1F);
        r = (r << 3) | (r >> 2);
        g = (g << 2) | (g >> 4);
        b = (b << 3) | (b >> 2);
        return 0xFF000000 | (r << 16) | (g << 8) | b;
    }

    private static uint Mix(uint a, uint b, int wa, int wb, int div)
    {
        uint Ch(int shift) => (uint)((((a >> shift) & 0xFF) * wa + ((b >> shift) & 0xFF) * wb) / div);
        return 0xFF000000 | (Ch(16) << 16) | (Ch(8) << 8) | Ch(0);
    }
}

/// <summary>Gravador de PNG RGBA 8 bits mínimo (sem dependências).</summary>
public static class PngWriter
{
    private static readonly uint[] CrcTable = BuildCrcTable();

    public static byte[] Encode(int width, int height, byte[] rgba)
    {
        if (rgba.Length != width * height * 4) throw new ArgumentException("Tamanho RGBA inválido", nameof(rgba));
        using var output = new MemoryStream();
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), height);
        ihdr[8] = 8; // bits por canal
        ihdr[9] = 6; // RGBA
        WriteChunk(output, "IHDR"u8, ihdr);

        using var raw = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(raw, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
        {
            for (int y = 0; y < height; y++)
            {
                z.WriteByte(0); // filtro "None"
                z.Write(rgba, y * width * 4, width * 4);
            }
        }
        WriteChunk(output, "IDAT"u8, raw.ToArray());
        WriteChunk(output, "IEND"u8, []);
        return output.ToArray();
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        output.Write(length);
        output.Write(type);
        output.Write(data);
        uint crc = Crc(Crc(0xFFFFFFFF, type), data) ^ 0xFFFFFFFF;
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        output.Write(crcBytes);
    }

    private static uint Crc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }
}
