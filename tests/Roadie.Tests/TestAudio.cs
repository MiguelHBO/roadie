using System.Buffers.Binary;
using Concentus;
using Roadie.Converter;

namespace Roadie.Tests;

/// <summary>PCM sintético com N canais: senoide de frequência própria por canal, ou silêncio.</summary>
public sealed class SyntheticPcm(int channels, double seconds, Func<int, bool>? audible = null, int sampleRate = 44100) : IPcmSource
{
    private readonly Func<int, bool> _audible = audible ?? (_ => true);
    private long _position;

    public int Channels => channels;
    public int SampleRate => sampleRate;
    public long TotalFrames { get; } = (long)(seconds * sampleRate);
    public long Position => _position;

    public int Read(float[] buffer, int offset, int count)
    {
        int frames = (int)Math.Min(count / channels, TotalFrames - _position);
        if (frames <= 0) return 0;
        for (int f = 0; f < frames; f++)
        {
            double t = (_position + f) / (double)sampleRate;
            for (int c = 0; c < channels; c++)
                buffer[offset + f * channels + c] = _audible(c) ? (float)(0.4 * Math.Sin(2 * Math.PI * (220 + 55 * c) * t)) : 0f;
        }
        _position += frames;
        return frames * channels;
    }

    public void Dispose() { }
}

/// <summary>Leitor Ogg Opus mínimo para os testes: confere CRC de cada página e aplica pre-skip e corte final.</summary>
public static class OpusTestReader
{
    public sealed record Decoded(float[] Interleaved, int Channels, int PreSkip, int InputRate)
    {
        public int Frames => Interleaved.Length / Channels;
        public double Seconds => Frames / 48000.0;
        public float Peak => Interleaved.Length == 0 ? 0 : Interleaved.Max(Math.Abs);
    }

    public static Decoded Decode(string path) => Decode(File.ReadAllBytes(path));

    public static Decoded Decode(byte[] bytes)
    {
        var packets = new List<byte[]>();
        var current = new MemoryStream();
        long lastGranule = 0;
        bool sawEos = false;
        int pos = 0;
        while (pos < bytes.Length)
        {
            Assert.True(bytes.AsSpan(pos).StartsWith("OggS"u8), $"Página Ogg inválida em {pos}");
            int segments = bytes[pos + 26];
            int length = 27 + segments;
            for (int i = 0; i < segments; i++) length += bytes[pos + 27 + i];
            var page = bytes.AsSpan(pos, length).ToArray();
            uint stored = BinaryPrimitives.ReadUInt32LittleEndian(page.AsSpan(22));
            page.AsSpan(22, 4).Clear();
            Assert.Equal(stored, OggCrc.Compute(page));

            long granule = BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(pos + 6));
            Assert.True(granule >= lastGranule, "Posição Ogg diminuiu");
            lastGranule = granule;
            if ((bytes[pos + 5] & 0x04) != 0) sawEos = true;

            int body = pos + 27 + segments;
            for (int i = 0; i < segments; i++)
            {
                int len = bytes[pos + 27 + i];
                current.Write(bytes, body, len);
                body += len;
                if (len < 255)
                {
                    packets.Add(current.ToArray());
                    current.SetLength(0);
                }
            }
            pos += length;
        }
        Assert.True(sawEos, "Sem página final (EOS)");

        var head = packets[0];
        Assert.True(head.AsSpan().StartsWith("OpusHead"u8));
        int channels = head[9];
        int preSkip = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(10));
        int inputRate = (int)BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(12));
        Assert.True(packets[1].AsSpan().StartsWith("OpusTags"u8));

        var decoder = OpusCodecFactory.CreateDecoder(48000, channels);
        var pcm = new List<float>();
        var buffer = new float[5760 * channels];
        foreach (var packet in packets.Skip(2))
        {
            int n = decoder.Decode(packet, buffer, 5760, false);
            pcm.AddRange(buffer.AsSpan(0, n * channels).ToArray());
        }
        long total = lastGranule - preSkip;
        var trimmed = pcm.Skip(preSkip * channels).Take((int)(total * channels)).ToArray();
        return new Decoded(trimmed, channels, preSkip, inputRate);
    }
}
