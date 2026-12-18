using System.Buffers.Binary;
using System.Text;

namespace Roadie.Core.Formats;

/// <summary>
/// Leitura dos metadados de um .sng (formato do Clone Hero):
/// "SNGPKG" + uint32 versão + 16 bytes de máscara XOR + seção de metadados
/// (uint64 tamanho, uint64 quantidade, pares int32+chave / int32+valor) + índice de arquivos.
/// </summary>
public static class SngMetadata
{
    public sealed record SngInfo(uint Version, IReadOnlyDictionary<string, string> Metadata, IReadOnlyList<SngEntry> Files);

    public sealed record SngEntry(string Name, ulong Length, ulong Offset);

    public static SngInfo Read(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Read(fs);
    }

    public static SngInfo Read(Stream stream)
    {
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        var magic = reader.ReadBytes(6);
        if (!magic.AsSpan().SequenceEqual("SNGPKG"u8)) throw new InvalidDataException("Não é um arquivo .sng");

        uint version = reader.ReadUInt32();
        reader.ReadBytes(16); // máscara XOR (só os dados dos arquivos são mascarados)

        ulong metadataLength = reader.ReadUInt64();
        long metadataEnd = stream.Position + checked((long)metadataLength);
        ulong count = reader.ReadUInt64();
        var metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (ulong i = 0; i < count && stream.Position < metadataEnd; i++)
        {
            var key = ReadString(reader);
            var value = ReadString(reader);
            metadata[key] = value;
        }
        stream.Position = metadataEnd;

        ulong fileIndexLength = reader.ReadUInt64();
        long fileIndexEnd = stream.Position + checked((long)fileIndexLength);
        ulong fileCount = reader.ReadUInt64();
        var files = new List<SngEntry>();
        for (ulong i = 0; i < fileCount && stream.Position < fileIndexEnd; i++)
        {
            int nameLength = reader.ReadByte();
            var name = Encoding.UTF8.GetString(reader.ReadBytes(nameLength));
            files.Add(new SngEntry(name, reader.ReadUInt64(), reader.ReadUInt64()));
        }
        return new SngInfo(version, metadata, files);
    }

    private static string ReadString(BinaryReader reader)
    {
        int length = reader.ReadInt32();
        if (length < 0 || length > 1 << 20) throw new InvalidDataException("Metadado inválido no .sng");
        return Encoding.UTF8.GetString(reader.ReadBytes(length));
    }

    /// <summary>Escreve um .sng (usado nos testes e, no futuro, para saída em .sng).</summary>
    public static void Write(Stream output, IReadOnlyDictionary<string, string> metadata, IReadOnlyList<(string Name, byte[] Data)> files)
    {
        var mask = new byte[16];
        Random.Shared.NextBytes(mask);
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        writer.Write("SNGPKG"u8);
        writer.Write(1u);
        writer.Write(mask);

        using (var meta = new MemoryStream())
        using (var mw = new BinaryWriter(meta, Encoding.UTF8))
        {
            mw.Write((ulong)metadata.Count);
            foreach (var (key, value) in metadata)
            {
                WriteString(mw, key);
                WriteString(mw, value);
            }
            mw.Flush();
            writer.Write((ulong)meta.Length);
            writer.Write(meta.ToArray());
        }

        // Índice de arquivos: deslocamentos absolutos a partir do início do .sng.
        long indexSize = 8 + files.Sum(f => 1 + Encoding.UTF8.GetByteCount(f.Name) + 16L);
        long dataStart = output.Position + 8 + indexSize + 8;
        writer.Write((ulong)indexSize);
        writer.Write((ulong)files.Count);
        long offset = dataStart;
        foreach (var (name, data) in files)
        {
            var nameBytes = Encoding.UTF8.GetBytes(name);
            writer.Write((byte)nameBytes.Length);
            writer.Write(nameBytes);
            writer.Write((ulong)data.Length);
            writer.Write((ulong)offset);
            offset += data.Length;
        }
        writer.Write((ulong)files.Sum(f => (long)f.Data.Length));
        foreach (var (_, data) in files)
        {
            var masked = new byte[data.Length];
            for (int i = 0; i < data.Length; i++)
            {
                masked[i] = (byte)(data[i] ^ mask[i & 0xF] ^ (byte)i);
            }
            writer.Write(masked);
        }
    }

    private static void WriteString(BinaryWriter writer, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    public static int ReadVersion(ReadOnlySpan<byte> header) => (int)BinaryPrimitives.ReadUInt32LittleEndian(header[6..]);
}
