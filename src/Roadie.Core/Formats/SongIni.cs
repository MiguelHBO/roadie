using System.Globalization;
using System.Text;

namespace Roadie.Core.Formats;

/// <summary>
/// Leitura e escrita de song.ini (seção [song], chaves sem diferenciar maiúsculas, ordem preservada).
/// </summary>
public sealed class SongIni
{
    private readonly List<KeyValuePair<string, string>> _values = new();

    public IReadOnlyList<KeyValuePair<string, string>> Values => _values;

    public string? this[string key]
    {
        get
        {
            foreach (var pair in _values)
            {
                if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase)) return pair.Value;
            }
            return null;
        }
        set
        {
            var index = _values.FindIndex(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase));
            if (value is null)
            {
                if (index >= 0) _values.RemoveAt(index);
                return;
            }
            var pair = new KeyValuePair<string, string>(key, value);
            if (index >= 0) _values[index] = pair;
            else _values.Add(pair);
        }
    }

    public void Set(string key, int? value)
    {
        if (value is not null) this[key] = value.Value.ToString(CultureInfo.InvariantCulture);
    }

    public void Set(string key, long? value)
    {
        if (value is not null) this[key] = value.Value.ToString(CultureInfo.InvariantCulture);
    }

    public void Set(string key, bool value) => this[key] = value ? "True" : "False";

    public int? GetInt(string key) =>
        int.TryParse(this[key], NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    public long? GetLong(string key) =>
        long.TryParse(this[key], NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    public static SongIni Parse(string text)
    {
        var ini = new SongIni();
        bool inSong = false;
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line[0] is ';' or '#' || line.StartsWith("//", StringComparison.Ordinal)) continue;
            if (line[0] == '[')
            {
                var end = line.IndexOf(']');
                var section = end > 0 ? line[1..end].Trim() : string.Empty;
                inSong = string.Equals(section, "song", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (!inSong) continue;
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            if (key.Length > 0) ini[key] = value;
        }
        return ini;
    }

    public static SongIni Load(string path) => Parse(ReadText(path));

    public string Serialize()
    {
        var sb = new StringBuilder();
        sb.Append("[song]\r\n");
        foreach (var (key, value) in _values)
        {
            // Quebras de linha quebrariam o formato.
            var clean = value.Replace("\r", " ").Replace("\n", " ");
            sb.Append(key).Append(" = ").Append(clean).Append("\r\n");
        }
        return sb.ToString();
    }

    public void Save(string path) => File.WriteAllText(path, Serialize(), new UTF8Encoding(false));

    private static string ReadText(string path)
    {
        var bytes = File.ReadAllBytes(path);
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // song.ini antigos costumam estar em Latin-1.
            return Encoding.Latin1.GetString(bytes);
        }
    }
}
