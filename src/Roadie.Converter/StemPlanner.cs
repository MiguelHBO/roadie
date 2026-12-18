using Roadie.Core.Formats;
using Roadie.Core.Settings;

namespace Roadie.Converter;

/// <summary>Um canal do mogg entrando em um stem, já com volume e pan aplicados (ganho esquerdo/direito).</summary>
public readonly record struct StemChannel(int Channel, float Left, float Right);

/// <summary>Um arquivo de áudio de saída (ex.: "guitar" → guitar.opus) e os canais do mogg que o compõem.</summary>
public sealed record StemPlan(string Name, IReadOnlyList<StemChannel> Channels)
{
    /// <summary>Opus é o primeiro formato da lista do YARG (SongEntry.IniBase.SupportedFormats).</summary>
    public string FileName => Name + ".opus";
}

/// <summary>
/// Separa os canais do mogg em stems com as mesmas regras do YARG.Core (SongEntry.RBCON.LoadAudio):
/// bateria dividida pelo número de canais, backing ("song") com os canais que não pertencem a nenhum instrumento.
/// </summary>
public static class StemPlanner
{
    public static List<StemPlan> Plan(RbSong song, int channelCount, AudioMode mode)
    {
        bool Valid(int c) => c >= 0 && c < channelCount;
        StemChannel Gain(int c) => ChannelGain(song, c);
        List<StemChannel> Channels(IEnumerable<int> indices) => indices.Where(Valid).Distinct().Select(Gain).ToList();

        var crowd = song.CrowdChannels.Where(Valid).ToHashSet();
        var plans = new List<StemPlan>();

        if (mode == AudioMode.Stereo)
        {
            // Mistura única: tudo menos a plateia, que o YARG trata à parte.
            var all = Channels(Enumerable.Range(0, channelCount).Where(c => !crowd.Contains(c)));
            if (all.Count > 0) plans.Add(new StemPlan("song", all));
            return plans;
        }

        var drums = song.DrumChannels.Where(Valid).ToArray();
        switch (drums.Length)
        {
            case 0:
                break;
            case 1 or 2:
                plans.Add(new StemPlan("drums", Channels(drums)));
                break;
            case 3: // kick mono, caixa/kit estéreo → (0) (1 2)
                plans.Add(new StemPlan("drums_1", Channels(drums[..1])));
                plans.Add(new StemPlan("drums_2", Channels(drums[1..3])));
                break;
            case 4: // kick, caixa, kit estéreo → (0) (1) (2 3)
                plans.Add(new StemPlan("drums_1", Channels(drums[..1])));
                plans.Add(new StemPlan("drums_2", Channels(drums[1..2])));
                plans.Add(new StemPlan("drums_3", Channels(drums[2..4])));
                break;
            case 5: // kick mono, caixa estéreo, kit estéreo → (0) (1 2) (3 4)
                plans.Add(new StemPlan("drums_1", Channels(drums[..1])));
                plans.Add(new StemPlan("drums_2", Channels(drums[1..3])));
                plans.Add(new StemPlan("drums_3", Channels(drums[3..5])));
                break;
            case 6: // tudo estéreo → (0 1) (2 3) (4 5)
                plans.Add(new StemPlan("drums_1", Channels(drums[..2])));
                plans.Add(new StemPlan("drums_2", Channels(drums[2..4])));
                plans.Add(new StemPlan("drums_3", Channels(drums[4..6])));
                break;
            default:
                // O YARG ignora bateria com mais de 6 canais; aqui ela vira um stem único para não se perder.
                plans.Add(new StemPlan("drums", Channels(drums)));
                break;
        }

        void Add(string name, int[] indices)
        {
            var channels = Channels(indices);
            if (channels.Count > 0) plans.Add(new StemPlan(name, channels));
        }

        Add("bass", song.BassChannels);
        Add("guitar", song.GuitarChannels);
        Add("keys", song.KeysChannels);
        Add("vocals", song.VocalsChannels);
        Add("crowd", song.CrowdChannels);

        var used = song.DrumChannels.Concat(song.BassChannels).Concat(song.GuitarChannels)
            .Concat(song.KeysChannels).Concat(song.VocalsChannels).Concat(song.CrowdChannels).ToHashSet();
        Add("song", Enumerable.Range(0, channelCount).Where(c => !used.Contains(c)).ToArray());

        return plans;
    }

    /// <summary>Pan de potência constante: θ = (pan+1)·π/4; L = v·cos θ; R = v·sin θ; v = 10^(dB/20).</summary>
    public static StemChannel ChannelGain(RbSong song, int channel)
    {
        float pan = channel < song.Pans.Length ? Math.Clamp(song.Pans[channel], -1f, 1f) : 0f;
        float db = channel < song.Volumes.Length ? song.Volumes[channel] : 0f;
        double volume = Math.Pow(10, db / 20.0);
        double theta = (pan + 1) * Math.PI / 4;
        return new StemChannel(channel, (float)(volume * Math.Cos(theta)), (float)(volume * Math.Sin(theta)));
    }
}
