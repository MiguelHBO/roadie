namespace Roadie.Core.IO;

/// <summary>
/// Movimentações com novas tentativas. No Windows, antivírus e indexador costumam abrir arquivos recém-gravados
/// por alguns instantes, e um Directory.Move logo em seguida falha com "acesso negado".
/// </summary>
public static class RetryingFileOps
{
    private static readonly int[] DelaysMs = [50, 100, 200, 400, 800, 1200, 2000, 3000];

    public static void MoveDirectory(string source, string destination) =>
        Retry(() => Directory.Move(source, destination), () => Directory.Exists(destination) && !Directory.Exists(source));

    public static void MoveFile(string source, string destination, bool overwrite = false) =>
        Retry(() => File.Move(source, destination, overwrite), () => File.Exists(destination) && !File.Exists(source));

    public static void Move(string source, string destination)
    {
        if (Directory.Exists(source)) MoveDirectory(source, destination);
        else MoveFile(source, destination);
    }

    private static void Retry(Action action, Func<bool> alreadyDone)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < DelaysMs.Length && !IsPermanent(ex))
            {
                if (alreadyDone()) return;
                Thread.Sleep(DelaysMs[attempt]);
            }
        }
    }

    /// <summary>Destino já existente, disco cheio ou caminho inexistente não melhoram com o tempo.</summary>
    private static bool IsPermanent(Exception ex) =>
        ex is FileNotFoundException or DirectoryNotFoundException or PathTooLongException
        || (ex.HResult & 0xFFFF) is 0x50 /* arquivo existe */ or 0xB7 /* já existe */ or 0x70 or 0x27 /* disco cheio */;
}
