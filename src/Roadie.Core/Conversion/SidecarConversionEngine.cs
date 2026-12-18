using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Roadie.Core.Conversion;

/// <summary>
/// Executa o conversor em processo separado (RF-CNV-008): uma falha no áudio ou no MIDI não derruba o launcher.
/// Protocolo: a requisição vai em JSON pela entrada padrão; o conversor responde com eventos NDJSON na saída padrão.
/// </summary>
public sealed class SidecarConversionEngine : IConversionEngine
{
    private readonly string _hostPath;
    private readonly TimeSpan _inactivityTimeout;

    public SidecarConversionEngine(string hostPath, TimeSpan? inactivityTimeout = null)
    {
        _hostPath = hostPath;
        _inactivityTimeout = inactivityTimeout ?? TimeSpan.FromMinutes(10);
    }

    public string Name => "roadie-native";

    public string Version => FileVersionInfo.GetVersionInfo(_hostPath).ProductVersion ?? "?";

    /// <summary>
    /// Na compilação de desenvolvimento o conversor fica em "converter\"; na versão publicada ele fica ao lado do
    /// Roadie.exe, usando o mesmo runtime .NET autocontido (e cada DLL continua um arquivo separado e substituível).
    /// </summary>
    public static string DefaultHostPath
    {
        get
        {
            var sub = Path.Combine(AppContext.BaseDirectory, "converter", "Roadie.ConverterHost.exe");
            if (File.Exists(sub)) return sub;
            var beside = Path.Combine(AppContext.BaseDirectory, "Roadie.ConverterHost.exe");
            return File.Exists(beside) ? beside : sub;
        }
    }

    public async Task<ConversionResult> ConvertAsync(ConversionRequest request, IProgress<ConversionEvent>? events, CancellationToken ct)
    {
        if (!File.Exists(_hostPath))
            return ConversionResult.Fail(Name, "?", ConversionErrors.EngineMissing);

        var version = Version;
        var psi = new ProcessStartInfo(_hostPath, "convert")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(false),
        };

        using var process = new Process { StartInfo = psi };
        try
        {
            process.Start();
        }
        catch (Exception ex)
        {
            return ConversionResult.Fail(Name, version, ConversionErrors.EngineMissing, ex.Message);
        }
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { /* sem permissão: segue normal */ }

        var stderr = new StringBuilder();
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (stderr) stderr.AppendLine(e.Data); };
        process.BeginErrorReadLine();

        await process.StandardInput.WriteAsync(JsonSerializer.Serialize(request, ConversionJson.Options));
        process.StandardInput.Close();

        ConversionResult? result = null;
        var songs = new List<ConvertedSong>();
        using var inactivity = new CancellationTokenSource(_inactivityTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, inactivity.Token);
        try
        {
            while (true)
            {
                var line = await process.StandardOutput.ReadLineAsync(linked.Token);
                if (line is null) break;
                inactivity.CancelAfter(_inactivityTimeout);
                if (line.Length == 0 || line[0] != '{') continue;

                ConversionEvent? evt;
                try { evt = JsonSerializer.Deserialize<ConversionEvent>(line, ConversionJson.Options); }
                catch (JsonException) { continue; }
                if (evt is null) continue;

                if (evt.Type == ConversionEventType.Song && evt.Song is not null) songs.Add(evt.Song);
                if (evt.Type == ConversionEventType.Result) result = evt.Result;
                events?.Report(evt);
            }
            await process.WaitForExitAsync(linked.Token);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            if (ct.IsCancellationRequested) throw;
            return ConversionResult.Fail(Name, version, ConversionErrors.Timeout);
        }

        if (result is not null) return result with { Engine = Name, EngineVersion = version };

        string tail;
        lock (stderr) tail = stderr.ToString().Trim();
        if (tail.Length > 2000) tail = tail[^2000..];
        Serilog.Log.Error("Conversor terminou sem resultado (código {Code}): {Stderr}", process.ExitCode, tail);
        return new ConversionResult
        {
            Success = false,
            Engine = Name,
            EngineVersion = version,
            Songs = songs,
            ErrorCode = ConversionErrors.EngineCrash,
            Message = ConversionErrors.Describe(ConversionErrors.EngineCrash) + (tail.Length > 0 ? " " + FirstLine(tail) : ""),
        };
    }

    private static string FirstLine(string text)
    {
        var i = text.IndexOfAny(['\r', '\n']);
        return i < 0 ? text : text[..i];
    }

    private static void Kill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { /* já saiu */ }
    }
}
