using System.Diagnostics;

namespace Roadie.Core.Game;

public sealed record LaunchResult(bool Started, string? Error, Process? Process);

/// <summary>Abre o YARG (RF-JOG-001..003). Argumentos conhecidos: -offline, -lang, -download-location, -persistent-data-path.</summary>
public static class GameLauncher
{
    public static LaunchResult Launch(string? exePath, string? arguments)
    {
        if (!YargLocator.IsValidExecutable(exePath))
            return new LaunchResult(false, "YARG.exe não encontrado. Indique o executável em Configurações → Jogo.", null);
        if (YargLocator.IsRunning())
            return new LaunchResult(false, "O YARG já está aberto.", null);

        try
        {
            var psi = new ProcessStartInfo(exePath!)
            {
                Arguments = arguments ?? "",
                WorkingDirectory = Path.GetDirectoryName(exePath)!,
                UseShellExecute = false,
            };
            var process = Process.Start(psi);
            return process is null
                ? new LaunchResult(false, "O Windows não iniciou o YARG.", null)
                : new LaunchResult(true, null, process);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new LaunchResult(false, "Falha ao abrir o YARG: " + ex.Message, null);
        }
    }
}
