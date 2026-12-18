using System.Text;
using System.Text.RegularExpressions;

namespace Roadie.Core.Formats;

/// <summary>
/// Nomes de pasta/arquivo seguros para o Windows.
/// Atenção: "CON" é um nome reservado — um arquivo chamado CON não pode ser criado.
/// </summary>
public static partial class SafeNames
{
    public const int DefaultMaxLength = 120;

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    [GeneratedRegex(@"<[^>]*>")]
    private static partial Regex RichTextTag();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    /// <summary>Remove tags de formatação do Clone Hero (ex.: &lt;color=#FF0000&gt;).</summary>
    public static string StripTags(string text) => RichTextTag().Replace(text, string.Empty);

    public static string Sanitize(string? name, int maxLength = DefaultMaxLength)
    {
        var text = StripTags(name ?? string.Empty);
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is '/' or '\\') sb.Append('-');
            else if (c < 32 || c is '<' or '>' or ':' or '"' or '|' or '?' or '*') continue;
            else sb.Append(c);
        }

        var result = Whitespace().Replace(sb.ToString(), " ").Trim().TrimEnd('.', ' ');
        if (result.Length > maxLength) result = result[..maxLength].TrimEnd('.', ' ');
        if (result.Length == 0) result = "Sem nome";

        var baseName = result.Split('.')[0].Trim();
        if (Reserved.Contains(baseName)) result = "_" + result;
        return result;
    }

    public static string SongFolderName(string? artist, string? title, string? charter)
    {
        artist = string.IsNullOrWhiteSpace(artist) ? null : StripTags(artist).Trim();
        title = string.IsNullOrWhiteSpace(title) ? null : StripTags(title).Trim();
        charter = string.IsNullOrWhiteSpace(charter) ? null : StripTags(charter).Trim();

        var name = (artist, title) switch
        {
            (not null, not null) => $"{artist} - {title}",
            (null, not null) => title,
            (not null, null) => artist,
            _ => "Sem nome",
        };
        if (charter is not null) name += $" ({charter})";
        return Sanitize(name);
    }

    /// <summary>Gera um caminho que ainda não existe: "Nome", "Nome (2)", "Nome (3)"...</summary>
    public static string UniquePath(string parentDirectory, string name)
    {
        var safe = Sanitize(name);
        var ext = string.Empty;
        var stem = safe;
        // Mantém a extensão de arquivos (ex.: Musica.sng → Musica (2).sng).
        var dot = safe.LastIndexOf('.');
        if (dot > 0 && safe.Length - dot <= 10 && !safe[(dot + 1)..].Contains(' '))
        {
            ext = safe[dot..];
            stem = safe[..dot];
        }

        var candidate = Path.Combine(parentDirectory, safe);
        for (int i = 2; Exists(candidate) || Exists(candidate + LibraryTempSuffix); i++)
        {
            candidate = Path.Combine(parentDirectory, $"{stem} ({i}){ext}");
        }
        return candidate;
    }

    /// <summary>Igual a <see cref="UniquePath(string, string)"/>, a partir de um caminho completo.</summary>
    public static string UniquePath(string fullPath) =>
        UniquePath(Path.GetDirectoryName(Path.GetFullPath(fullPath))!, Path.GetFileName(fullPath));

    public const string LibraryTempSuffix = ".roadie-tmp";

    private static bool Exists(string path) => Directory.Exists(path) || File.Exists(path);
}
