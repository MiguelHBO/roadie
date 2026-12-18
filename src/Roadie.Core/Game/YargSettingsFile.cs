using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Roadie.Core.Game;

public enum SongFolderChange { Added, AlreadyPresent, YargRunning, SettingsNotFound, UnknownFormat, Failed }

/// <summary>
/// Lê e altera a lista "SongFolders" do settings.json do YARG (RF-JOG-004).
/// Só altera com o jogo fechado, faz backup antes e recusa formatos que não reconhece.
/// </summary>
public static class YargSettingsFile
{
    public const string SongFoldersKey = "SongFolders";

    public static List<string>? ReadSongFolders(string settingsPath)
    {
        try
        {
            if (!File.Exists(settingsPath)) return null;
            if (JsonNode.Parse(File.ReadAllText(settingsPath), documentOptions: JsonOptions) is not JsonObject root) return null;
            if (root[SongFoldersKey] is not JsonArray folders) return null;
            return folders.Select(n => n?.GetValueKind() == JsonValueKind.String ? n.GetValue<string>() : null)
                .Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!).ToList();
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException)
        {
            return null;
        }
    }

    public static bool Contains(IEnumerable<string> folders, string folder)
    {
        var wanted = Normalize(folder);
        return folders.Any(f => string.Equals(Normalize(f), wanted, StringComparison.OrdinalIgnoreCase));
    }

    public static SongFolderChange AddSongFolder(string settingsPath, string folder, Func<bool>? isYargRunning = null)
    {
        isYargRunning ??= YargLocator.IsRunning;
        if (!File.Exists(settingsPath)) return SongFolderChange.SettingsNotFound;

        string text;
        JsonObject root;
        try
        {
            text = File.ReadAllText(settingsPath);
            if (JsonNode.Parse(text, documentOptions: JsonOptions) is not JsonObject parsed) return SongFolderChange.UnknownFormat;
            root = parsed;
        }
        catch (JsonException)
        {
            return SongFolderChange.UnknownFormat;
        }

        if (root[SongFoldersKey] is not JsonArray folders) return SongFolderChange.UnknownFormat;
        if (folders.Any(n => n?.GetValueKind() != JsonValueKind.String)) return SongFolderChange.UnknownFormat;
        if (Contains(folders.Select(n => n!.GetValue<string>()), folder)) return SongFolderChange.AlreadyPresent;

        // O YARG grava settings.json ao fechar: alterar com ele aberto seria desfeito.
        if (isYargRunning()) return SongFolderChange.YargRunning;

        try
        {
            var backup = $"{settingsPath}.roadie-bak-{DateTime.Now:yyyyMMdd-HHmmss}";
            File.Copy(settingsPath, backup, overwrite: false);

            folders.Add(Normalize(folder));
            var output = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            var temp = settingsPath + ".roadie-tmp";
            File.WriteAllText(temp, output, new UTF8Encoding(false));
            File.Replace(temp, settingsPath, null);
            return SongFolderChange.Added;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Serilog.Log.Error(ex, "Falha ao alterar {Path}", settingsPath);
            return SongFolderChange.Failed;
        }
    }

    public static string Describe(SongFolderChange change) => change switch
    {
        SongFolderChange.Added => "Pasta adicionada ao YARG. Ele vai varrer as músicas na próxima abertura.",
        SongFolderChange.AlreadyPresent => "A pasta já está configurada no YARG.",
        SongFolderChange.YargRunning => "Feche o YARG para o Roadie adicionar a pasta de músicas.",
        SongFolderChange.SettingsNotFound => "Abra o YARG uma vez para ele criar as configurações, ou adicione a pasta em Configurações → Músicas → Pastas de músicas.",
        SongFolderChange.UnknownFormat => "O formato das configurações do YARG mudou. Adicione a pasta manualmente em Configurações → Músicas → Pastas de músicas.",
        _ => "Não foi possível alterar as configurações do YARG.",
    };

    private static readonly JsonDocumentOptions JsonOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    private static string Normalize(string path)
    {
        try { return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch { return path.Trim(); }
    }
}

public sealed record BadSongEntry(string Path, IReadOnlyList<string> Reasons)
{
    /// <summary>Motivo em português, quando conhecido.</summary>
    public string Summary => Reasons.Count == 0 ? "Rejeitada pelo YARG." : BadSongsFile.Translate(Reasons[0]);
}

/// <summary>badsongs.txt: "Total Errors: N", linha vazia, e blocos "caminho / motivos / linha vazia".</summary>
public static class BadSongsFile
{
    public static List<BadSongEntry> Read(string path)
    {
        if (!File.Exists(path)) return [];
        try { return Parse(File.ReadAllLines(path)); }
        catch (IOException) { return []; }
    }

    public static List<BadSongEntry> Parse(IEnumerable<string> lines)
    {
        var entries = new List<BadSongEntry>();
        string? current = null;
        var reasons = new List<string>();
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            if (line.StartsWith("Total Errors:", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.Length == 0)
            {
                if (current is not null) entries.Add(new BadSongEntry(current, reasons.ToList()));
                current = null;
                reasons.Clear();
                continue;
            }
            if (current is null) current = line;
            else reasons.Add(line);
        }
        if (current is not null) entries.Add(new BadSongEntry(current, reasons.ToList()));
        return entries;
    }

    /// <summary>Caminho da música a que a entrada se refere ("pacote - nó" vira o caminho do pacote).</summary>
    public static bool Matches(BadSongEntry entry, string songPath)
    {
        var p = songPath.TrimEnd(System.IO.Path.DirectorySeparatorChar);
        if (entry.Path.Equals(p, StringComparison.OrdinalIgnoreCase)
            || entry.Path.StartsWith(p + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return true;
        // Entradas de CON vêm como "<pacote> - <nó>"; o nó não tem barras, o que evita casar
        // "Banda" com a pasta "Banda - Musica\notes.chart".
        var prefix = p + " - ";
        return entry.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && entry.Path.AsSpan(prefix.Length).IndexOfAny('\\', '/') < 0;
    }

    public static string Translate(string reason) => reason switch
    {
        _ when reason.StartsWith("No audio", StringComparison.OrdinalIgnoreCase) => "Sem áudio junto do chart.",
        _ when reason.StartsWith("Name metadata", StringComparison.OrdinalIgnoreCase) => "Falta o nome da música no song.ini.",
        _ when reason.StartsWith("No notes", StringComparison.OrdinalIgnoreCase) => "O chart não tem notas.",
        _ when reason.Contains("encryption", StringComparison.OrdinalIgnoreCase) => "Áudio (mogg) ausente ou criptografado.",
        _ when reason.StartsWith("Corruption", StringComparison.OrdinalIgnoreCase) => "song.ini ou chart corrompido.",
        _ when reason.StartsWith("Path too long", StringComparison.OrdinalIgnoreCase) => "Caminho longo demais para o Windows.",
        _ when reason.StartsWith("Multiple sub files", StringComparison.OrdinalIgnoreCase) => "Arquivos ou pastas com o mesmo nome no mesmo lugar.",
        _ when reason.StartsWith("Loose chart", StringComparison.OrdinalIgnoreCase) => "Charts soltos impediram a leitura das subpastas.",
        _ when reason.StartsWith("Error occured while parsing DTA", StringComparison.OrdinalIgnoreCase) => "Erro no songs.dta.",
        _ when reason.Contains("resolution", StringComparison.OrdinalIgnoreCase) => "Resolução inválida no chart.",
        _ when reason.StartsWith("File structure invalid", StringComparison.OrdinalIgnoreCase) => ".sng inválido ou corrompido.",
        _ => reason,
    };
}
