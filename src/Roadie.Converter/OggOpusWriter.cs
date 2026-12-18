using System.Buffers.Binary;
using System.Text;
using Concentus;
using Concentus.Enums;

namespace Roadie.Converter;

/// <summary>
/// Codifica um stem estéreo em Ogg Opus (RFC 7845) de forma incremental.
/// O muxer é próprio para gravar o pre-skip e a posição final corretos: sem isso o áudio
/// sairia atrasado em relação ao chart (o encoder tem lookahead) e com silêncio extra no fim.
/// </summary>
public sealed class OggOpusWriter : IDisposable
{
    public const int OpusRate = 48_000;
    private const int Channels = 2;
    private const int FrameSize = 960; // 20 ms
    private const int MaxPacket = 4000;

    private readonly Stream _output;
    private readonly IOpusEncoder _encoder;
    private readonly IResampler? _resampler;
    private readonly int _inputRate;
    private readonly int _preSkip;
    private readonly uint _serial = (uint)Random.Shared.Next();
    private readonly List<byte[]> _pagePackets = [];
    private readonly byte[] _packetBuffer = new byte[MaxPacket];
    private float[] _pending = new float[FrameSize * Channels * 4];
    private int _pendingFrames;
    private float[] _resampled = [];
    private uint _pageSequence;
    private long _encodedSamples;
    private long _inputFrames;
    private bool _finished;

    public OggOpusWriter(string path, int inputRate, int bitrateKbps)
        : this(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16), inputRate, bitrateKbps)
    {
        Path = path;
    }

    public OggOpusWriter(Stream output, int inputRate, int bitrateKbps)
    {
        _output = output;
        _inputRate = inputRate;
        OpusCodecFactory.AttemptToUseNativeLibrary = false;
        _encoder = OpusCodecFactory.CreateEncoder(OpusRate, Channels, OpusApplication.OPUS_APPLICATION_AUDIO);
        _encoder.Bitrate = Math.Clamp(bitrateKbps, 32, 256) * 1000;
        _encoder.Complexity = 10;
        _encoder.UseVBR = true;
        _encoder.SignalType = OpusSignal.OPUS_SIGNAL_MUSIC;

        if (inputRate != OpusRate)
        {
            _resampler = ResamplerFactory.CreateResampler(Channels, inputRate, OpusRate, 10);
            _resampler.SkipZeroes(); // alinha a saída do resampler com a entrada
        }
        _preSkip = _encoder.Lookahead;

        WritePage([OpusHead()], granule: 0, bos: true, eos: false);
        WritePage([OpusTags()], granule: 0, bos: false, eos: false);
    }

    public string? Path { get; }

    /// <summary>Maior amplitude absoluta recebida (para descartar stems silenciosos).</summary>
    public float Peak { get; private set; }

    public int PreSkip => _preSkip;

    /// <summary>Recebe <paramref name="frames"/> amostras por canal (esquerdo/direito separados).</summary>
    public void Write(float[] left, float[] right, int frames)
    {
        if (frames <= 0) return;
        var interleaved = new float[frames * Channels];
        float peak = Peak;
        for (int i = 0; i < frames; i++)
        {
            float l = Math.Clamp(left[i], -1f, 1f), r = Math.Clamp(right[i], -1f, 1f);
            interleaved[i * 2] = l;
            interleaved[i * 2 + 1] = r;
            float a = Math.Max(Math.Abs(l), Math.Abs(r));
            if (a > peak) peak = a;
        }
        Peak = peak;
        _inputFrames += frames;
        Push(interleaved, frames);
    }

    public void Finish()
    {
        if (_finished) return;
        _finished = true;

        // Esvazia o resampler com silêncio e completa o último quadro; o encoder precisa de mais um quadro
        // de silêncio para soltar o lookahead. A posição final do Ogg corta tudo o que passar do áudio real.
        if (_resampler is not null)
        {
            int flush = _resampler.InputLatency + 64;
            Push(new float[flush * Channels], flush);
        }
        int padding = (FrameSize - _pendingFrames % FrameSize) % FrameSize + FrameSize;
        AppendPending(new float[padding * Channels], padding);
        EncodePending(final: true);
        _output.Flush();
    }

    private void Push(float[] interleaved, int frames)
    {
        if (_resampler is null)
        {
            AppendPending(interleaved, frames);
        }
        else
        {
            int capacity = (int)((long)frames * OpusRate / _inputRate) + 64;
            if (_resampled.Length < capacity * Channels) _resampled = new float[capacity * Channels];
            int inLen = frames, outLen = capacity;
            _resampler.ProcessInterleaved(interleaved.AsSpan(0, frames * Channels), ref inLen, _resampled.AsSpan(0, capacity * Channels), ref outLen);
            AppendPending(_resampled, outLen);
        }
        EncodePending(final: false);
    }

    private void AppendPending(float[] interleaved, int frames)
    {
        int needed = (_pendingFrames + frames) * Channels;
        if (_pending.Length < needed) Array.Resize(ref _pending, Math.Max(needed, _pending.Length * 2));
        Array.Copy(interleaved, 0, _pending, _pendingFrames * Channels, frames * Channels);
        _pendingFrames += frames;
    }

    private void EncodePending(bool final)
    {
        int offset = 0;
        while (_pendingFrames - offset >= FrameSize)
        {
            int length = _encoder.Encode(_pending.AsSpan(offset * Channels, FrameSize * Channels), FrameSize, _packetBuffer, MaxPacket);
            if (length < 0) throw new InvalidOperationException($"Falha no encoder Opus ({length}).");
            _pagePackets.Add(_packetBuffer.AsSpan(0, length).ToArray());
            _encodedSamples += FrameSize;
            offset += FrameSize;
            // Durante o Finish tudo vai na última página: uma página intermediária com o silêncio de enchimento
            // teria posição maior que a final, o que é inválido no Ogg.
            if (!_finished && _pagePackets.Count >= 50) FlushPage(final: false);
        }
        if (offset > 0)
        {
            Array.Copy(_pending, offset * Channels, _pending, 0, (_pendingFrames - offset) * Channels);
            _pendingFrames -= offset;
        }
        if (final) FlushPage(final: true);
    }

    private void FlushPage(bool final)
    {
        if (_pagePackets.Count == 0 && !final) return;
        long granule = _encodedSamples;
        if (final)
        {
            long realSamples = (long)Math.Round(_inputFrames * (double)OpusRate / _inputRate);
            granule = Math.Min(_encodedSamples, _preSkip + realSamples);
        }
        WritePage(_pagePackets.ToArray(), granule, bos: false, eos: final);
        _pagePackets.Clear();
    }

    private byte[] OpusHead()
    {
        var head = new byte[19];
        "OpusHead"u8.CopyTo(head);
        head[8] = 1;
        head[9] = Channels;
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(10), (ushort)_preSkip);
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(12), (uint)_inputRate);
        BinaryPrimitives.WriteInt16LittleEndian(head.AsSpan(16), 0);
        head[18] = 0; // mapeamento 0: mono/estéreo
        return head;
    }

    private static byte[] OpusTags()
    {
        var vendor = Encoding.UTF8.GetBytes("Roadie (Concentus)");
        var tags = new byte[8 + 4 + vendor.Length + 4];
        "OpusTags"u8.CopyTo(tags);
        BinaryPrimitives.WriteUInt32LittleEndian(tags.AsSpan(8), (uint)vendor.Length);
        vendor.CopyTo(tags, 12);
        BinaryPrimitives.WriteUInt32LittleEndian(tags.AsSpan(12 + vendor.Length), 0);
        return tags;
    }

    private void WritePage(IReadOnlyList<byte[]> packets, long granule, bool bos, bool eos)
    {
        var lacing = new List<byte>();
        foreach (var packet in packets)
        {
            int remaining = packet.Length;
            while (remaining >= 255) { lacing.Add(255); remaining -= 255; }
            lacing.Add((byte)remaining);
        }
        if (lacing.Count > 255) throw new InvalidOperationException("Página Ogg com segmentos demais.");

        int bodyLength = packets.Sum(p => p.Length);
        var page = new byte[27 + lacing.Count + bodyLength];
        "OggS"u8.CopyTo(page);
        page[4] = 0;
        page[5] = (byte)((bos ? 0x02 : 0) | (eos ? 0x04 : 0));
        BinaryPrimitives.WriteInt64LittleEndian(page.AsSpan(6), granule);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(14), _serial);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(18), _pageSequence++);
        page[26] = (byte)lacing.Count;
        lacing.CopyTo(page, 27);
        int pos = 27 + lacing.Count;
        foreach (var packet in packets)
        {
            packet.CopyTo(page, pos);
            pos += packet.Length;
        }
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(22), OggCrc.Compute(page));
        _output.Write(page);
    }

    public void Dispose() => _output.Dispose();
}

/// <summary>CRC-32 do Ogg: polinômio 0x04C11DB7, sem reflexão, valor inicial 0.</summary>
public static class OggCrc
{
    private static readonly uint[] Table = BuildTable();

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint r = i << 24;
            for (int j = 0; j < 8; j++) r = (r & 0x80000000) != 0 ? (r << 1) ^ 0x04C11DB7 : r << 1;
            table[i] = r;
        }
        return table;
    }

    public static uint Compute(ReadOnlySpan<byte> data)
    {
        uint crc = 0;
        foreach (var b in data) crc = (crc << 8) ^ Table[((crc >> 24) & 0xFF) ^ b];
        return crc;
    }
}
