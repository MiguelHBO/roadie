using System.Text;
using System.Text.Json;
using Roadie.Converter;
using Roadie.Core.Conversion;

// Processo conversor (RF-CNV-008). Uso: Roadie.ConverterHost convert  < requisição JSON
// Saída: um evento JSON por linha (NDJSON); o último é do tipo "result".

Console.OutputEncoding = new UTF8Encoding(false);
Console.InputEncoding = new UTF8Encoding(false);

if (args.Length > 0 && args[0] is "--version" or "-v")
{
    Console.WriteLine(new NativeConversionEngine().Version);
    return 0;
}
if (args.Length == 0 || args[0] != "convert")
{
    Console.Error.WriteLine("Uso: Roadie.ConverterHost convert < requisicao.json");
    return 2;
}

var stdout = Console.Out;
var gate = new object();
void Emit(ConversionEvent e)
{
    var line = JsonSerializer.Serialize(e, ConversionJson.Options);
    lock (gate)
    {
        stdout.WriteLine(line);
        stdout.Flush();
    }
}

var engine = new NativeConversionEngine();
ConversionRequest? request;
try
{
    request = JsonSerializer.Deserialize<ConversionRequest>(Console.In.ReadToEnd(), ConversionJson.Options);
}
catch (JsonException ex)
{
    Emit(new ConversionEvent { Type = ConversionEventType.Result, Result = ConversionResult.Fail(engine.Name, engine.Version, "INTERNAL_ERROR", "Requisição inválida: " + ex.Message) });
    return 3;
}
if (request is null)
{
    Emit(new ConversionEvent { Type = ConversionEventType.Result, Result = ConversionResult.Fail(engine.Name, engine.Version, "INTERNAL_ERROR", "Requisição vazia.") });
    return 3;
}

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

var lastProgress = DateTime.MinValue;
var events = new SyncProgress(e =>
{
    if (e.Type == ConversionEventType.Progress)
    {
        var now = DateTime.UtcNow;
        if (now - lastProgress < TimeSpan.FromMilliseconds(250) && e.Progress < 1) return;
        lastProgress = now;
    }
    Emit(e);
});

ConversionResult result;
try
{
    result = engine.Convert(request, events, cts.Token);
}
catch (OperationCanceledException)
{
    result = ConversionResult.Fail(engine.Name, engine.Version, ConversionErrors.Cancelled);
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex);
    result = ConversionResult.Fail(engine.Name, engine.Version, "INTERNAL_ERROR", ex.Message);
}

Emit(new ConversionEvent { Type = ConversionEventType.Result, Result = result });
return result.Success ? 0 : 1;

/// <summary>IProgress síncrono: Progress&lt;T&gt; usaria o thread pool e poderia reordenar eventos.</summary>
internal sealed class SyncProgress(Action<ConversionEvent> handler) : IProgress<ConversionEvent>
{
    public void Report(ConversionEvent value) => handler(value);
}
