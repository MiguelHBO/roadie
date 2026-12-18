using System.Reflection;
using NVorbis;
using Roadie.Core.Conversion;
using Roadie.Core.Formats;
using Roadie.Core.IO;

namespace Roadie.Converter;

/// <summary>
/// Motor de conversão nativo (CON/LIVE ou ex-CON → formato de PC), sem C3 nem Nautilus.
/// Para cada música do songs.dta: notes.mid, stems OGG (mesmas regras de mixagem do YARG), album.png e song.ini.
/// </summary>
public sealed class NativeConversionEngine : IConversionEngine
{
    private const int ChunkFrames = 44_100;
    /// <summary>-60 dBFS: abaixo disso o stem é considerado vazio (ex.: canal de plateia sem conteúdo).</summary>
    private const float SilenceThreshold = 0.001f;

    private readonly Func<Stream, IPcmSource> _decoder;

    /// <param name="decoder">Decodificador do OGG do mogg; o padrão é NVorbis. Os testes injetam PCM sintético.</param>
    public NativeConversionEngine(Func<Stream, IPcmSource>? decoder = null)
    {
        _decoder = decoder ?? (s => new VorbisPcmSource(s));
    }

    /// <summary>Qualidade 1–10 → bitrate Opus por stem estéreo: 64 a 208 kbps (padrão 5 = 128 kbps).</summary>
    public static int BitrateFor(int quality) => 64 + (Math.Clamp(quality, 1, 10) - 1) * 16;

    public string Name => "roadie-native";

    public string Version { get; } =
        typeof(NativeConversionEngine).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? typeof(NativeConversionEngine).Assembly.GetName().Version?.ToString() ?? "0";

    public Task<ConversionResult> ConvertAsync(ConversionRequest request, IProgress<ConversionEvent>? events, CancellationToken ct) =>
        Task.Run(() => Convert(request, events, ct), ct);

    public ConversionResult Convert(ConversionRequest request, IProgress<ConversionEvent>? events, CancellationToken ct)
    {
        var package = SongPackage.TryOpen(request.Input);
        if (package is null)
            return ConversionResult.Fail(Name, Version, ConversionErrors.CorruptPackage, "Não foi possível abrir o pacote (CON/LIVE ou pasta songs).");

        try
        {
            IReadOnlyList<RbSong> songs;
            try
            {
                songs = package.ReadSongs();
            }
            catch (Exception ex)
            {
                return ConversionResult.Fail(Name, Version, ConversionErrors.CorruptPackage, "songs.dta ilegível: " + ex.Message);
            }
            if (songs.Count == 0)
                return ConversionResult.Fail(Name, Version, ConversionErrors.CorruptPackage, "O pacote não tem músicas no songs.dta.");

            Directory.CreateDirectory(request.OutputDir);
            var results = new List<ConvertedSong>();
            for (int i = 0; i < songs.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var song = songs[i];
                int index = i;
                events?.Report(ConversionEvent.ForLog("info", $"Convertendo \"{song.Artist} - {song.Title}\" ({i + 1}/{songs.Count})"));
                var progress = new Action<double, string>((p, stage) =>
                    events?.Report(ConversionEvent.ForProgress((index + p) / songs.Count, stage)));

                ConvertedSong converted;
                try
                {
                    converted = ConvertSong(package, song, request, progress, ct);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (IOException ex) when ((ex.HResult & 0xFFFF) is 0x70 or 0x27)
                {
                    converted = Failed(song, ConversionErrors.DiskFull, ConversionErrors.Describe(ConversionErrors.DiskFull));
                }
                catch (Exception ex)
                {
                    converted = Failed(song, "INTERNAL_ERROR", ex.Message);
                }

                results.Add(converted);
                events?.Report(new ConversionEvent { Type = ConversionEventType.Song, Song = converted });
                if (!converted.Success)
                    events?.Report(ConversionEvent.ForLog("error", $"{song.Title}: {converted.ErrorCode} {converted.Message}"));
            }

            bool any = results.Any(r => r.Success);
            return new ConversionResult
            {
                Success = any,
                Engine = Name,
                EngineVersion = Version,
                Songs = results,
                ErrorCode = any ? null : results.FirstOrDefault()?.ErrorCode,
                Message = any ? null : results.FirstOrDefault()?.Message,
            };
        }
        finally
        {
            (package as IDisposable)?.Dispose();
        }
    }

    private ConvertedSong ConvertSong(ISongPackage package, RbSong song, ConversionRequest request,
        Action<double, string> progress, CancellationToken ct)
    {
        var warnings = new List<string>();

        // Áudio primeiro: um mogg criptografado inviabiliza a música inteira.
        if (!package.HasFile(song.MoggPath))
            return Failed(song, ConversionErrors.AudioDecodeFailed, "O pacote não tem o áudio (.mogg) desta música.");
        MoggHeader header;
        using (var probe = package.OpenRead(song.MoggPath)) header = MoggHeader.Read(probe);
        if (header.IsEncrypted)
            return Failed(song, ConversionErrors.EncryptedAudio, ConversionErrors.Describe(ConversionErrors.EncryptedAudio));

        if (!package.HasFile(song.MidiPath))
            return Failed(song, ConversionErrors.MidiInvalid, "O pacote não tem o chart (.mid) desta música.");
        var midi = package.ReadAllBytes(song.MidiPath);
        if (!LooksLikeMidi(midi))
            return Failed(song, ConversionErrors.MidiInvalid, ConversionErrors.Describe(ConversionErrors.MidiInvalid));

        var folder = SafeNames.UniquePath(request.OutputDir, SafeNames.SongFolderName(song.Artist, song.Title, song.Charter));
        var temp = folder + ".parcial";
        if (Directory.Exists(temp)) Directory.Delete(temp, true);
        Directory.CreateDirectory(temp);
        try
        {
            File.WriteAllBytes(Path.Combine(temp, "notes.mid"), midi);
            progress(0.02, "Convertendo áudio");

            try
            {
                EncodeAudio(package, song, header, temp, request.Options, warnings, p => progress(0.02 + p * 0.93, "Convertendo áudio"), ct);
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException
                                           or NotSupportedException or EndOfStreamException or InvalidOperationException)
            {
                Directory.Delete(temp, true);
                return Failed(song, ConversionErrors.AudioDecodeFailed, $"{ConversionErrors.Describe(ConversionErrors.AudioDecodeFailed)} ({ex.Message})");
            }

            progress(0.96, "Capa e song.ini");
            if (package.HasFile(song.AlbumArtPath))
            {
                try
                {
                    File.WriteAllBytes(Path.Combine(temp, "album.png"), XboxTexture.ToPng(package.ReadAllBytes(song.AlbumArtPath)));
                }
                catch (Exception ex)
                {
                    warnings.Add("Capa não convertida: " + ex.Message);
                }
            }

            SongIniBuilder.Build(song, request.Options).Save(Path.Combine(temp, "song.ini"));
            Roadie.Core.IO.RetryingFileOps.MoveDirectory(temp, folder);
        }
        catch
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
            throw;
        }

        progress(1, "Concluído");
        return new ConvertedSong
        {
            ShortName = song.ShortName,
            Title = song.Title,
            Artist = song.Artist,
            Charter = song.Charter,
            OutputPath = folder,
            Warnings = warnings,
        };
    }

    private void EncodeAudio(ISongPackage package, RbSong song, MoggHeader header, string folder, ConversionOptions options,
        List<string> warnings, Action<double> progress, CancellationToken ct)
    {
        using var mogg = package.OpenRead(song.MoggPath);
        using var ogg = new OffsetStream(mogg, header.OggOffset, ownsInner: false);
        using var reader = _decoder(ogg);

        int channels = reader.Channels;
        if (channels <= 0) throw new InvalidDataException("Áudio sem canais.");
        if (song.ChannelCount > 0 && song.ChannelCount != channels)
            warnings.Add($"O songs.dta descreve {song.ChannelCount} canais, mas o áudio tem {channels}.");

        var plans = StemPlanner.Plan(song, channels, options.AudioMode);
        if (plans.Count == 0) throw new InvalidDataException("Nenhum canal de áudio utilizável.");

        int bitrate = BitrateFor(options.AudioQuality);
        var writers = plans.Select(p => new OggOpusWriter(Path.Combine(folder, p.FileName), reader.SampleRate, bitrate)).ToList();
        try
        {
            var input = new float[ChunkFrames * channels];
            var buffers = plans.Select(_ => new[] { new float[ChunkFrames], new float[ChunkFrames] }).ToList();
            long total = Math.Max(1, reader.TotalFrames);

            while (true)
            {
                ct.ThrowIfCancellationRequested();
                int read = reader.Read(input, 0, input.Length);
                int frames = read / channels;
                if (frames == 0) break;

                // Mistura e codificação de cada stem em paralelo: decodifica uma vez, codifica N.
                Parallel.For(0, plans.Count, new ParallelOptions { CancellationToken = ct }, s =>
                {
                    var left = buffers[s][0];
                    var right = buffers[s][1];
                    Array.Clear(left, 0, frames);
                    Array.Clear(right, 0, frames);
                    foreach (var channel in plans[s].Channels)
                    {
                        int c = channel.Channel;
                        float gl = channel.Left, gr = channel.Right;
                        for (int f = 0, i = c; f < frames; f++, i += channels)
                        {
                            float sample = input[i];
                            left[f] += sample * gl;
                            right[f] += sample * gr;
                        }
                    }
                    writers[s].Write(left, right, frames);
                });

                progress(Math.Clamp(reader.Position / (double)total, 0, 1));
            }

            foreach (var writer in writers) writer.Finish();
        }
        finally
        {
            foreach (var writer in writers) writer.Dispose();
        }

        // Stems silenciosos (ex.: crowd vazio) só ocupariam espaço.
        if (writers.Any(w => w.Peak >= SilenceThreshold)) // se tudo for silêncio, mantém para o erro ficar visível
        {
            foreach (var writer in writers.Where(w => w.Peak < SilenceThreshold)) File.Delete(writer.Path!);
        }
    }

    public static bool LooksLikeMidi(ReadOnlySpan<byte> data) =>
        data.Length > 22 && data.StartsWith("MThd"u8) && data.IndexOf("MTrk"u8) > 0;

    private static ConvertedSong Failed(RbSong song, string code, string message) => new()
    {
        ShortName = song.ShortName,
        Title = song.Title,
        Artist = song.Artist,
        Charter = song.Charter,
        ErrorCode = code,
        Message = message,
    };
}
