using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Roadie.Core.Formats;

namespace Roadie.Core.Library;

/// <summary>
/// Chave lógica (seção 16.2): artista | título | charter normalizados.
/// Só sugere "provavelmente a mesma música" — nunca decide sozinha.
/// </summary>
public static partial class LogicalKey
{
    [GeneratedRegex(@"\s*[\(\[]?\s*(feat\.?|ft\.?|featuring)\s+[^\)\]]*[\)\]]?", RegexOptions.IgnoreCase)]
    private static partial Regex Featuring();

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex NonAlphanumeric();

    public static string? From(string? artist, string? title, string? charter)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        return $"{Normalize(artist)}|{Normalize(title)}|{Normalize(charter)}";
    }

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var text = SafeNames.StripTags(value);
        text = Featuring().Replace(text, " ");
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        }
        text = sb.ToString().ToLowerInvariant().Replace("&", " and ");
        text = NonAlphanumeric().Replace(text, " ").Trim();
        if (text.StartsWith("the ", StringComparison.Ordinal)) text = text[4..];
        return text;
    }
}
