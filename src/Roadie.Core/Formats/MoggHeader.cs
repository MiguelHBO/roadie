using System.Buffers.Binary;

namespace Roadie.Core.Formats;

/// <summary>
/// Cabeçalho de um .mogg: int32 versão + int32 deslocamento do OGG (little-endian).
/// Versão 0x0A = OGG sem criptografia (mesma regra do YARG.Core: UNENCRYPTED_MOGG).
/// </summary>
public readonly record struct MoggHeader(int Version, int OggOffset)
{
    public const int Unencrypted = 0x0A;
    public const int YargMogg = 0xF0;

    /// <summary>Versões que o YARG aceita (SongEntry.RBCON.IsSupportedMoggVersion): 0x0A e 0xF0. As demais são criptografadas.</summary>
    public bool IsEncrypted => Version is not (Unencrypted or YargMogg);

    public static MoggHeader Read(Stream stream)
    {
        Span<byte> buffer = stackalloc byte[8];
        stream.ReadExactly(buffer);
        return new MoggHeader(
            BinaryPrimitives.ReadInt32LittleEndian(buffer),
            BinaryPrimitives.ReadInt32LittleEndian(buffer[4..]));
    }

    public static MoggHeader Read(ReadOnlySpan<byte> data) => new(
        BinaryPrimitives.ReadInt32LittleEndian(data),
        BinaryPrimitives.ReadInt32LittleEndian(data[4..]));
}
