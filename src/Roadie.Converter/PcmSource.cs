using NVorbis;

namespace Roadie.Converter;

/// <summary>Fonte de áudio PCM intercalado (float, -1..1). Separada para permitir testes com N canais sintéticos.</summary>
public interface IPcmSource : IDisposable
{
    int Channels { get; }
    int SampleRate { get; }
    /// <summary>Total de quadros (amostras por canal), ou 0 se desconhecido.</summary>
    long TotalFrames { get; }
    long Position { get; }
    /// <summary>Lê até <paramref name="count"/> floats intercalados; retorna quantos leu (0 no fim).</summary>
    int Read(float[] buffer, int offset, int count);
}

/// <summary>OGG Vorbis (o conteúdo de um .mogg sem criptografia), decodificado com NVorbis.</summary>
public sealed class VorbisPcmSource : IPcmSource
{
    private readonly VorbisReader _reader;

    public VorbisPcmSource(Stream ogg)
    {
        _reader = new VorbisReader(ogg, closeOnDispose: false);
    }

    public int Channels => _reader.Channels;
    public int SampleRate => _reader.SampleRate;
    public long TotalFrames => Math.Max(0, _reader.TotalSamples);
    public long Position => _reader.SamplePosition;

    public int Read(float[] buffer, int offset, int count) => _reader.ReadSamples(buffer, offset, count);

    public void Dispose() => _reader.Dispose();
}
