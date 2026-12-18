using System.Buffers.Binary;
using System.Text;
using OggVorbisEncoder;
using Encoding = System.Text.Encoding;

namespace Roadie.Tests;

/// <summary>Pasta temporária apagada no fim do teste.</summary>
public sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "roadie-tests", Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Sub(params string[] parts)
    {
        var p = System.IO.Path.Combine([Path, .. parts]);
        Directory.CreateDirectory(p);
        return p;
    }

    public string File(string relative, byte[] data)
    {
        var p = System.IO.Path.Combine(Path, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p)!);
        System.IO.File.WriteAllBytes(p, data);
        return p;
    }

    public void Dispose()
    {
        try { Directory.Delete(Path, true); } catch { /* arquivos presos por antivírus etc. */ }
    }
}

/// <summary>Geradores de arquivos sintéticos (não há CONs reais no ambiente de teste).</summary>
public static class Fixtures
{
    public const int SampleRate = 44100;

    /// <summary>
    /// OGG Vorbis estéreo com uma senoide por canal (ou silêncio). O OggVorbisEncoder só gera arquivos
    /// corretos em estéreo — mono e mais de 2 canais saem corrompidos — por isso os testes multicanal usam <see cref="SyntheticPcm"/>.
    /// </summary>
    public static byte[] Ogg(int channels, double seconds, Func<int, bool>? audible = null)
    {
        if (channels != 2) throw new ArgumentOutOfRangeException(nameof(channels), "Só estéreo é confiável no encoder de teste.");
        audible ??= _ => true;
        int frames = (int)(SampleRate * seconds);
        var data = new float[channels][];
        for (int c = 0; c < channels; c++)
        {
            data[c] = new float[frames];
            if (!audible(c)) continue;
            double freq = 220 + 55 * c;
            for (int i = 0; i < frames; i++) data[c][i] = (float)(0.4 * Math.Sin(2 * Math.PI * freq * i / SampleRate));
        }

        using var output = new MemoryStream();
        var info = VorbisInfo.InitVariableBitRate(channels, SampleRate, 0.1f);
        var ogg = new OggStream(1234);
        ogg.PacketIn(HeaderPacketBuilder.BuildInfoPacket(info));
        ogg.PacketIn(HeaderPacketBuilder.BuildCommentsPacket(new Comments()));
        ogg.PacketIn(HeaderPacketBuilder.BuildBooksPacket(info));
        Flush(ogg, output, true);
        var state = ProcessingState.Create(info);
        const int block = 1024;
        for (int offset = 0; ; offset += block)
        {
            bool end = offset >= frames;
            if (end) state.WriteEndOfStream();
            else state.WriteData(data, Math.Min(block, frames - offset), offset);
            while (!ogg.Finished && state.PacketOut(out var packet))
            {
                ogg.PacketIn(packet);
                Flush(ogg, output, false);
            }
            if (end) break;
        }
        Flush(ogg, output, true);
        return output.ToArray();
    }

    private static void Flush(OggStream ogg, Stream output, bool force)
    {
        while (ogg.PageOut(out var page, force))
        {
            output.Write(page.Header);
            output.Write(page.Body);
        }
    }

    /// <summary>.mogg = int32 versão + int32 deslocamento + (tabela, aqui só preenchimento) + OGG.</summary>
    public static byte[] Mogg(byte[] ogg, int version = 0x0A)
    {
        const int offset = 32;
        var result = new byte[offset + ogg.Length];
        BinaryPrimitives.WriteInt32LittleEndian(result, version);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4), offset);
        ogg.CopyTo(result, offset);
        return result;
    }

    /// <summary>MIDI mínimo válido (formato 1, uma faixa com tempo e fim de faixa).</summary>
    public static byte[] Midi()
    {
        var ms = new MemoryStream();
        ms.Write("MThd"u8);
        ms.Write([0, 0, 0, 6, 0, 1, 0, 1, 0x01, 0xE0]);
        byte[] track = [0x00, 0xFF, 0x51, 0x03, 0x07, 0xA1, 0x20, 0x00, 0xFF, 0x2F, 0x00];
        ms.Write("MTrk"u8);
        ms.Write([0, 0, 0, (byte)track.Length]);
        ms.Write(track);
        return ms.ToArray();
    }

    /// <summary>Textura Xbox DXT1 (32 bytes de cabeçalho + blocos com bytes trocados em pares) de cor sólida.</summary>
    public static byte[] XboxDxt1(int width, int height, ushort rgb565 = 0xF800)
    {
        int blocks = Math.Max(1, width / 4) * Math.Max(1, height / 4);
        var data = new byte[32 + blocks * 8];
        data[0] = 1;
        data[1] = 4;
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(2), 0x08);
        data[6] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(7), (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(9), (ushort)height);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(11), (ushort)(width / 2));
        for (int b = 0; b < blocks; b++)
        {
            var block = data.AsSpan(32 + b * 8, 8);
            // Bloco DXT1 em little-endian: color0, color1, índices (todos 0 → color0)...
            BinaryPrimitives.WriteUInt16LittleEndian(block, rgb565);
            BinaryPrimitives.WriteUInt16LittleEndian(block[2..], 0);
            // ...e com os bytes trocados em pares, como no Xbox 360.
            for (int i = 0; i < 8; i += 2) (block[i], block[i + 1]) = (block[i + 1], block[i]);
        }
        return data;
    }

    public sealed record DtaSong(
        string Node, string Title, string Artist, string Charter, string? Album = "Album de Teste",
        int[]? Drums = null, int[]? Bass = null, int[]? Guitar = null, int[]? Vocals = null, int[]? Crowd = null,
        int Channels = 9, int GuitarRank = 221, int DrumRank = 124);

    public static string Dta(params DtaSong[] songs)
    {
        var sb = new StringBuilder();
        foreach (var s in songs)
        {
            string Arr(int[]? a) => a is null ? "" : string.Join(' ', a);
            sb.AppendLine($"({s.Node}");
            sb.AppendLine($"   (name \"{s.Title}\")");
            sb.AppendLine($"   (artist \"{s.Artist}\")");
            sb.AppendLine("   (master TRUE)");
            sb.AppendLine("   (song");
            sb.AppendLine($"      (name \"songs/{s.Node}/{s.Node}\")");
            sb.AppendLine("      (tracks (");
            if (s.Drums is not null) sb.AppendLine($"         (drum ({Arr(s.Drums)}))");
            if (s.Bass is not null) sb.AppendLine($"         (bass ({Arr(s.Bass)}))");
            if (s.Guitar is not null) sb.AppendLine($"         (guitar ({Arr(s.Guitar)}))");
            if (s.Vocals is not null) sb.AppendLine($"         (vocals ({Arr(s.Vocals)}))");
            sb.AppendLine("      ))");
            sb.AppendLine($"      (pans ({string.Join(' ', Enumerable.Range(0, s.Channels).Select(i => i % 2 == 0 ? "-1.0" : "1.0"))}))");
            sb.AppendLine($"      (vols ({string.Join(' ', Enumerable.Repeat("0.0", s.Channels))}))");
            sb.AppendLine($"      (cores ({string.Join(' ', Enumerable.Repeat("-1", s.Channels))}))");
            if (s.Crowd is not null) sb.AppendLine($"      (crowd_channels {Arr(s.Crowd)})");
            sb.AppendLine("   )");
            sb.AppendLine($"   (rank (drum {s.DrumRank}) (guitar {s.GuitarRank}) (bass 181) (vocals 132) (keys 0) (band 243))");
            sb.AppendLine("   (genre rock)");
            sb.AppendLine("   (year_released 2020)");
            if (s.Album is not null) sb.AppendLine($"   (album_name \"{s.Album}\")");
            sb.AppendLine($"   (author \"{s.Charter}\")");
            sb.AppendLine("   (preview 1000 3000)");
            sb.AppendLine("   (song_length 2000)");
            sb.AppendLine("   (game_origin ugc_plus)");
            sb.AppendLine(")");
        }
        return sb.ToString();
    }

    /// <summary>
    /// Música padrão com 6 canais (o encoder usado nos testes não gera OGG com mais de 6):
    /// bateria 0, baixo 1, guitarra 2, vocal 3, backing 4, plateia 5 (silenciosa).
    /// </summary>
    public static DtaSong StandardSong(string node = "testsong", string title = "Musica de Teste", string artist = "Artista X", string charter = "Charter Y") =>
        new(node, title, artist, charter, Drums: [0], Bass: [1], Guitar: [2], Vocals: [3], Crowd: [5], Channels: 6);

    /// <summary>Música de 2 canais (guitarra 0, backing 1), para os testes que decodificam o mogg de verdade.</summary>
    public static DtaSong StereoSong(string node = "stereo", string title = "Musica Estereo", string artist = "Artista X", string charter = "Charter Y") =>
        new(node, title, artist, charter, Guitar: [0], Channels: 2);

    /// <summary>Arquivos internos de um pacote (caminho interno → bytes), como num CON. O mogg é sempre estéreo.</summary>
    public static List<(string Path, byte[] Data)> PackageFiles(int moggVersion = 0x0A, double seconds = 1.0, params DtaSong[] songs)
    {
        if (songs.Length == 0) songs = [StandardSong()];
        var files = new List<(string, byte[])> { ("songs/songs.dta", Encoding.Latin1.GetBytes(Dta(songs))) };
        foreach (var s in songs)
        {
            var ogg = Ogg(2, seconds);
            files.Add(($"songs/{s.Node}/{s.Node}.mid", Midi()));
            files.Add(($"songs/{s.Node}/{s.Node}.mogg", Mogg(ogg, moggVersion)));
            files.Add(($"songs/{s.Node}/gen/{s.Node}_keep.png_xbox", XboxDxt1(16, 16)));
        }
        return files;
    }

    /// <summary>Pasta ex-CON: &lt;dir&gt;\songs\songs.dta etc. Retorna a pasta "songs".</summary>
    public static string ExCon(string dir, List<(string Path, byte[] Data)> files)
    {
        foreach (var (path, data) in files)
        {
            var full = System.IO.Path.Combine(dir, path.Replace('/', System.IO.Path.DirectorySeparatorChar));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, data);
        }
        return System.IO.Path.Combine(dir, "songs");
    }

    /// <summary>
    /// Pacote CON (STFS) mínimo no layout lido pelo YARG.Core: tabela de arquivos no bloco 0, arquivos contíguos
    /// a partir do bloco 1, entryID 0xAD0E (sem deslocamento de tabelas de hash). Limite: 170 blocos.
    /// </summary>
    public static byte[] Con(List<(string Path, byte[] Data)> files)
    {
        const int firstBlock = 0xC000, blockSize = 0x1000;
        var listings = new List<(string Name, short Parent, bool Dir, byte[]? Data)>();
        var dirIndex = new Dictionary<string, short>();

        short DirFor(string path)
        {
            var slash = path.LastIndexOf('/');
            if (slash < 0) return -1;
            var dir = path[..slash];
            if (dirIndex.TryGetValue(dir, out var idx)) return idx;
            var parent = DirFor(dir);
            listings.Add((dir[(dir.LastIndexOf('/') + 1)..], parent, true, null));
            return dirIndex[dir] = (short)(listings.Count - 1);
        }

        foreach (var (path, data) in files)
        {
            var parent = DirFor(path);
            listings.Add((path[(path.LastIndexOf('/') + 1)..], parent, false, data));
        }
        if (listings.Count > 64) throw new InvalidOperationException("Fixture: mais de 64 entradas.");

        int nextBlock = 1;
        var placed = new List<(int Block, int Count)>();
        foreach (var l in listings)
        {
            int count = l.Data is null ? 0 : (l.Data.Length + blockSize - 1) / blockSize;
            placed.Add((l.Data is null ? 0 : nextBlock, count));
            nextBlock += count;
        }
        if (nextBlock >= 170) throw new InvalidOperationException("Fixture: pacote grande demais para o layout simples.");

        var image = new byte[firstBlock + nextBlock * blockSize];
        "CON "u8.CopyTo(image);
        BinaryPrimitives.WriteInt32BigEndian(image.AsSpan(0x340), 0xAD0E);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(0x37C), 1);
        image[0x37E] = 0; image[0x37F] = 0; image[0x380] = 0;

        for (int i = 0; i < listings.Count; i++)
        {
            var (name, parent, dir, data) = listings[i];
            var entry = image.AsSpan(firstBlock + i * 0x40, 0x40);
            var nameBytes = Encoding.ASCII.GetBytes(name);
            nameBytes.CopyTo(entry);
            entry[0x28] = (byte)((dir ? 0x80 : 0x40) | (nameBytes.Length & 0x3F));
            var (block, count) = placed[i];
            entry[0x29] = (byte)count; entry[0x2A] = (byte)(count >> 8); entry[0x2B] = (byte)(count >> 16);
            entry[0x2C] = (byte)count; entry[0x2D] = (byte)(count >> 8); entry[0x2E] = (byte)(count >> 16);
            entry[0x2F] = (byte)block; entry[0x30] = (byte)(block >> 8); entry[0x31] = (byte)(block >> 16);
            BinaryPrimitives.WriteInt16BigEndian(entry[0x32..], parent);
            BinaryPrimitives.WriteInt32BigEndian(entry[0x34..], data?.Length ?? 0);
            if (data is not null) data.CopyTo(image, firstBlock + block * blockSize);
        }
        return image;
    }

    /// <summary>Pasta de música de PC (song.ini + notes.chart + song.ogg).</summary>
    public static string PcSong(string dir, string title = "Musica PC", string artist = "Banda PC", string charter = "Fulano")
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(System.IO.Path.Combine(dir, "song.ini"),
            $"[song]\r\nname = {title}\r\nartist = {artist}\r\ncharter = {charter}\r\nsong_length = 1000\r\n");
        File.WriteAllText(System.IO.Path.Combine(dir, "notes.chart"),
            "[Song]\r\n{\r\n  Resolution = 192\r\n}\r\n[SyncTrack]\r\n{\r\n  0 = B 120000\r\n}\r\n[ExpertSingle]\r\n{\r\n  0 = N 0 0\r\n}\r\n");
        File.WriteAllBytes(System.IO.Path.Combine(dir, "song.ogg"), Ogg(2, 0.3));
        return dir;
    }
}
