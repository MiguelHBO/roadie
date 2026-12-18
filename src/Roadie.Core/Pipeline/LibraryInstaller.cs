using Roadie.Core.Formats;
using Roadie.Core.IO;
using Roadie.Core.Library;

namespace Roadie.Core.Pipeline;

/// <summary>
/// Coloca uma música na biblioteca de forma atômica (seção 8.3): o YARG nunca vê nada pela metade.
/// Mesmo volume: renomeação. Volumes diferentes: cópia para "*.roadie-tmp", verificação e renomeação.
/// </summary>
public static class LibraryInstaller
{
    /// <summary>Instala <paramref name="source"/> em <paramref name="target"/> (que não pode existir).</summary>
    /// <param name="move">true para mover (staging do launcher); false para copiar (arquivos do usuário).</param>
    public static string Install(string source, string target, bool move, CancellationToken ct = default)
    {
        if (File.Exists(target) || Directory.Exists(target))
            throw new IOException($"O destino já existe: {target}");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        bool isDirectory = Directory.Exists(source);
        if (!isDirectory && !File.Exists(source)) throw new FileNotFoundException("Origem não encontrada.", source);

        if (move && SameVolume(source, target))
        {
            if (isDirectory) RetryingFileOps.MoveDirectory(source, target);
            else RetryingFileOps.MoveFile(source, target);
            return target;
        }

        var temp = SafeNames.UniquePath(target + SafeNames.LibraryTempSuffix);
        try
        {
            if (isDirectory) CopyDirectory(source, temp, ct);
            else CopyFile(source, temp, ct);
            Verify(source, temp, ct);
            if (isDirectory) RetryingFileOps.MoveDirectory(temp, target);
            else RetryingFileOps.MoveFile(temp, target);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }

        if (move) TryDelete(source);
        return target;
    }

    /// <summary>
    /// Substitui <paramref name="existing"/> pelo conteúdo de <paramref name="source"/>, no mesmo caminho.
    /// A versão antiga vai para a Lixeira só depois que a nova estiver completa no lugar.
    /// </summary>
    public static string Replace(string source, string existing, bool move, ITrash trash, CancellationToken ct = default)
    {
        var parked = SafeNames.UniquePath(existing + ".antiga" + SafeNames.LibraryTempSuffix);
        bool hadExisting = File.Exists(existing) || Directory.Exists(existing);
        if (hadExisting)
        {
            if (Directory.Exists(existing)) RetryingFileOps.MoveDirectory(existing, parked);
            else RetryingFileOps.MoveFile(existing, parked);
        }

        try
        {
            Install(source, existing, move, ct);
        }
        catch
        {
            // Devolve a versão antiga ao lugar se a nova não pôde ser instalada.
            if (hadExisting && !File.Exists(existing) && !Directory.Exists(existing))
            {
                if (Directory.Exists(parked)) RetryingFileOps.MoveDirectory(parked, existing);
                else if (File.Exists(parked)) RetryingFileOps.MoveFile(parked, existing);
            }
            throw;
        }

        if (hadExisting)
        {
            try { trash.Delete(parked); }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Não foi possível enviar {Path} para a Lixeira", parked);
                TryDelete(parked);
            }
        }
        return existing;
    }

    public static bool SameVolume(string a, string b) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    private static void CopyDirectory(string source, string destination, CancellationToken ct)
    {
        Directory.CreateDirectory(destination);
        foreach (var dir in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, dir)));
        }
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            CopyFile(file, Path.Combine(destination, Path.GetRelativePath(source, file)), ct);
        }
    }

    private static void CopyFile(string source, string destination, CancellationToken ct)
    {
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20);
        input.CopyToAsync(output, 1 << 20, ct).GetAwaiter().GetResult();
        output.Flush(flushToDisk: true);
    }

    /// <summary>Confere tamanho e hash BLAKE3 de cada arquivo copiado.</summary>
    private static void Verify(string source, string copy, CancellationToken ct)
    {
        IEnumerable<(string From, string To)> pairs = Directory.Exists(source)
            ? Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)
                .Select(f => (f, Path.Combine(copy, Path.GetRelativePath(source, f))))
            : [(source, copy)];

        foreach (var (from, to) in pairs)
        {
            ct.ThrowIfCancellationRequested();
            var a = new FileInfo(from);
            var b = new FileInfo(to);
            if (!b.Exists || a.Length != b.Length ||
                ContentHasher.HashFileUncached(from) != ContentHasher.HashFileUncached(to))
                throw new IOException($"A cópia de \"{a.Name}\" não confere com o original.");
        }
    }

    /// <summary>Apaga arquivo ou pasta, sem lançar exceção (só registra no log).</summary>
    public static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, true);
            else if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Não foi possível apagar {Path}", path);
        }
    }
}
