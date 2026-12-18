using Roadie.Core.Formats;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace Roadie.Core.Pipeline;

public sealed record ExtractionLimits
{
    public long MaxTotalBytes { get; init; } = 8L * 1024 * 1024 * 1024;
    public int MaxEntries { get; init; } = 10_000;
    /// <summary>Razão máxima entre tamanho extraído e tamanho do arquivo compactado (bomba de compressão).</summary>
    public double MaxRatio { get; init; } = 100;
    /// <summary>Abaixo deste total a razão não é verificada (arquivos de texto pequenos comprimem muito).</summary>
    public long RatioCheckFloor { get; init; } = 256L * 1024 * 1024;

    public static ExtractionLimits Default { get; } = new();
}

public sealed class ExtractionResult
{
    public List<string> Files { get; } = [];
    public List<string> SkippedDangerous { get; } = [];
    public List<string> Warnings { get; } = [];
    public long TotalBytes { get; set; }
}

/// <summary>Falha com código estável, mapeado para mensagem em português na interface.</summary>
public sealed class PipelineException(string code, string message, Exception? inner = null) : Exception(message, inner)
{
    public string Code { get; } = code;
}

/// <summary>
/// Extrai .zip/.rar/.7z com as proteções da especificação (RF-INS-004): sem zip-slip, sem links simbólicos,
/// limites de tamanho/quantidade/razão, e executáveis/scripts nunca são gravados em disco.
/// </summary>
public static class ArchiveExtractor
{
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static ExtractionResult Extract(
        string archivePath,
        string destination,
        ExtractionLimits? limits = null,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        limits ??= ExtractionLimits.Default;
        Directory.CreateDirectory(destination);
        var destRoot = Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var result = new ExtractionResult();

        IArchive archive;
        try
        {
            archive = ArchiveFactory.OpenArchive(archivePath, new ReaderOptions());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new PipelineException("CORRUPT_ARCHIVE", "Não foi possível abrir o arquivo compactado (corrompido ou formato desconhecido).", ex);
        }

        using (archive)
        {
            List<IArchiveEntry> entries;
            try
            {
                entries = archive.Entries.ToList();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new PipelineException(IsPasswordError(ex) ? "ARCHIVE_PASSWORD" : "CORRUPT_ARCHIVE",
                    IsPasswordError(ex) ? "O arquivo compactado tem senha." : "O arquivo compactado está corrompido.", ex);
            }

            if (archive.IsEncrypted || entries.Any(e => e.IsEncrypted))
                throw new PipelineException("ARCHIVE_PASSWORD", "O arquivo compactado tem senha. O Roadie não extrai arquivos protegidos.");

            var files = entries.Where(e => !e.IsDirectory).ToList();
            if (files.Count > limits.MaxEntries)
                throw new PipelineException("ARCHIVE_TOO_MANY_FILES", $"O arquivo compactado tem {files.Count} arquivos (limite {limits.MaxEntries}).");

            long declared = files.Sum(e => Math.Max(0, e.Size));
            if (declared > limits.MaxTotalBytes)
                throw new PipelineException("ARCHIVE_TOO_LARGE", $"O conteúdo extraído teria {Bytes(declared)} (limite {Bytes(limits.MaxTotalBytes)}).");

            long packed = Math.Max(1, new FileInfo(archivePath).Length);
            if (declared > limits.RatioCheckFloor && declared / (double)packed > limits.MaxRatio)
                throw new PipelineException("ARCHIVE_BOMB", "O arquivo compactado parece uma bomba de compressão e foi recusado.");

            long written = 0;
            long budget = Math.Max(1, declared);
            void ExtractEntry(IEntry entry, Func<Stream> open)
            {
                ct.ThrowIfCancellationRequested();
                if (entry.IsDirectory) return;

                var key = entry.Key ?? "";
                if (!string.IsNullOrEmpty(entry.LinkTarget))
                {
                    result.Warnings.Add($"Link simbólico ignorado: {key}");
                    return;
                }

                var relative = SafeRelativePath(key);
                if (relative is null)
                {
                    result.Warnings.Add($"Caminho inseguro ignorado: {key}");
                    return;
                }

                if (IsJunk(relative)) return;

                if (FileSignature.IsDangerousName(relative))
                {
                    result.SkippedDangerous.Add(relative);
                    return;
                }

                var target = Path.GetFullPath(Path.Combine(destRoot, relative));
                if (!target.StartsWith(destRoot, StringComparison.OrdinalIgnoreCase))
                {
                    result.Warnings.Add($"Caminho fora da pasta de extração ignorado: {key}");
                    return;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                target = SafeNames.UniquePath(target);
                try
                {
                    using var input = open();
                    using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
                    var buffer = new byte[1 << 16];
                    int n;
                    while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        written += n;
                        // O tamanho declarado pode mentir: o limite vale para os bytes realmente gravados.
                        if (written > limits.MaxTotalBytes)
                            throw new PipelineException("ARCHIVE_TOO_LARGE", $"O conteúdo extraído passou de {Bytes(limits.MaxTotalBytes)}.");
                        output.Write(buffer, 0, n);
                        progress?.Report(Math.Min(1, written / (double)budget));
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException and not PipelineException)
                {
                    TryDelete(target);
                    throw new PipelineException(IsPasswordError(ex) ? "ARCHIVE_PASSWORD" : "CORRUPT_ARCHIVE",
                        $"Falha ao extrair \"{key}\": {ex.Message}", ex);
                }
                catch
                {
                    TryDelete(target);
                    throw;
                }

                // Executável disfarçado (ex.: "song.ogg" com cabeçalho MZ) também é descartado.
                if (FileSignature.Detect(target) is FileKind.Executable or FileKind.Script)
                {
                    TryDelete(target);
                    result.SkippedDangerous.Add(relative);
                    return;
                }

                result.Files.Add(target);
            }

            // Arquivos sólidos (.7z, RAR sólido) só podem ser lidos em sequência; abrir entrada a entrada seria O(n²).
            if (archive.IsSolid || archive.Type == ArchiveType.SevenZip)
            {
                using var reader = archive.ExtractAllEntries();
                while (reader.MoveToNextEntry()) ExtractEntry(reader.Entry, reader.OpenEntryStream);
            }
            else
            {
                foreach (var entry in entries) ExtractEntry(entry, entry.OpenEntryStream);
            }

            result.TotalBytes = written;
            progress?.Report(1);
            return result;
        }
    }

    /// <summary>Normaliza o caminho de uma entrada; null se for absoluto, tiver ".." ou fluxo alternativo (":").</summary>
    public static string? SafeRelativePath(string key)
    {
        var normalized = key.Replace('\\', '/').Trim();
        if (normalized.Length == 0 || normalized.StartsWith('/') || normalized.Contains(':')) return null;

        var segments = new List<string>();
        foreach (var raw in normalized.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (raw == ".") continue;
            if (raw == "..") return null;
            var segment = SanitizeSegment(raw);
            if (segment.Length == 0) return null;
            segments.Add(segment);
        }
        return segments.Count == 0 ? null : string.Join(Path.DirectorySeparatorChar, segments);
    }

    /// <summary>Sobras de outros sistemas que nunca fazem parte de uma música.</summary>
    public static bool IsJunk(string relativePath)
    {
        var segments = relativePath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(s => s.Equals("__MACOSX", StringComparison.OrdinalIgnoreCase))) return true;
        var name = segments.LastOrDefault() ?? "";
        return name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase)
            || name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)
            || name.Equals(".DS_Store", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("._", StringComparison.Ordinal);
    }

    private static string SanitizeSegment(string segment)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = segment.Select(c => invalid.Contains(c) || c < 32 ? '_' : c).ToArray();
        var cleaned = new string(chars).TrimEnd('.', ' ');
        var stem = cleaned.Split('.')[0];
        if (ReservedNames.Contains(stem)) cleaned = "_" + cleaned;
        return cleaned;
    }

    private static bool IsPasswordError(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            var name = e.GetType().Name;
            if (name.Contains("Password", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Crypt", StringComparison.OrdinalIgnoreCase) ||
                e.Message.Contains("password", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* melhor esforço */ }
    }

    internal static string Bytes(long value) => value switch
    {
        >= 1L << 30 => $"{value / (double)(1L << 30):0.#} GB",
        >= 1L << 20 => $"{value / (double)(1L << 20):0.#} MB",
        >= 1L << 10 => $"{value / 1024.0:0.#} KB",
        _ => $"{value} B",
    };
}
