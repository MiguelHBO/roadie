using System.Text.Json;
using System.Text.Json.Serialization;
using Roadie.Core.Settings;

namespace Roadie.Core.Conversion;

public sealed record ConversionOptions
{
    public AudioMode AudioMode { get; init; } = AudioMode.Stems;
    /// <summary>Qualidade de 1 a 10 → Opus de 64 a 208 kbps por stem estéreo (padrão 5 = 128 kbps).</summary>
    public int AudioQuality { get; init; } = 5;
    public bool WriteHopoThreshold { get; init; }
    public bool UseSubgenre { get; init; }
}

public sealed record ConversionRequest
{
    /// <summary>Pacote CON/LIVE ou pasta ex-CON (a pasta "songs" ou a pasta que a contém).</summary>
    public required string Input { get; init; }
    /// <summary>Pasta onde cada música convertida vira uma subpasta.</summary>
    public required string OutputDir { get; init; }
    public ConversionOptions Options { get; init; } = new();
    public string? JobId { get; init; }
}

public sealed record ConvertedSong
{
    public string? ShortName { get; init; }
    public string? Title { get; init; }
    public string? Artist { get; init; }
    public string? Charter { get; init; }
    /// <summary>Pasta gerada (formato de PC). Null em caso de falha.</summary>
    public string? OutputPath { get; init; }
    public string? ErrorCode { get; init; }
    public string? Message { get; init; }
    public List<string> Warnings { get; init; } = [];
    public bool Success => ErrorCode is null && OutputPath is not null;
}

public sealed record ConversionResult
{
    public bool Success { get; init; }
    public string Engine { get; init; } = "";
    public string EngineVersion { get; init; } = "";
    public List<ConvertedSong> Songs { get; init; } = [];
    /// <summary>Erro do pacote inteiro (ex.: corrompido). Erros por música ficam em <see cref="Songs"/>.</summary>
    public string? ErrorCode { get; init; }
    public string? Message { get; init; }

    public static ConversionResult Fail(string engine, string version, string code, string? message = null) => new()
    {
        Success = false, Engine = engine, EngineVersion = version, ErrorCode = code,
        Message = message ?? ConversionErrors.Describe(code),
    };
}

public enum ConversionEventType { Progress, Log, Song, Result }

/// <summary>Uma linha do protocolo NDJSON entre o launcher e o processo conversor.</summary>
public sealed record ConversionEvent
{
    public ConversionEventType Type { get; init; }
    public double? Progress { get; init; }
    public string? Stage { get; init; }
    public string? Level { get; init; }
    public string? Message { get; init; }
    public ConvertedSong? Song { get; init; }
    public ConversionResult? Result { get; init; }

    public static ConversionEvent ForProgress(double value, string? stage = null) =>
        new() { Type = ConversionEventType.Progress, Progress = value, Stage = stage };

    public static ConversionEvent ForLog(string level, string message) =>
        new() { Type = ConversionEventType.Log, Level = level, Message = message };
}

public interface IConversionEngine
{
    string Name { get; }
    string Version { get; }
    Task<ConversionResult> ConvertAsync(ConversionRequest request, IProgress<ConversionEvent>? events, CancellationToken ct);
}

public static class ConversionJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };
}

/// <summary>Códigos de erro estáveis da conversão, com mensagens para o usuário (seção 10 da especificação).</summary>
public static class ConversionErrors
{
    public const string UnsupportedFormat = "UNSUPPORTED_FORMAT";
    public const string CorruptPackage = "CORRUPT_PACKAGE";
    public const string EncryptedAudio = "ENCRYPTED_AUDIO_UNSUPPORTED";
    public const string MidiInvalid = "MIDI_INVALID";
    public const string AudioDecodeFailed = "AUDIO_DECODE_FAILED";
    public const string DiskFull = "DISK_FULL";
    public const string Timeout = "TIMEOUT";
    public const string EngineCrash = "ENGINE_CRASH";
    public const string EngineMissing = "ENGINE_MISSING";
    public const string Cancelled = "CANCELLED";

    private static readonly Dictionary<string, string> Messages = new(StringComparer.OrdinalIgnoreCase)
    {
        [UnsupportedFormat] = "Formato não suportado.",
        [CorruptPackage] = "O pacote está corrompido ou incompleto. Tente baixar de novo.",
        [EncryptedAudio] = "O áudio desta música é criptografado. Nem o YARG nem o Roadie conseguem usá-lo.",
        [MidiInvalid] = "O chart (MIDI) desta música está inválido.",
        [AudioDecodeFailed] = "Não foi possível decodificar o áudio da música.",
        [DiskFull] = "Espaço em disco insuficiente.",
        [Timeout] = "A conversão demorou demais e foi interrompida.",
        [EngineCrash] = "O conversor fechou inesperadamente.",
        [EngineMissing] = "O conversor não foi encontrado na instalação do Roadie.",
        [Cancelled] = "Cancelado.",
        ["CORRUPT_ARCHIVE"] = "O arquivo compactado está corrompido ou incompleto.",
        ["ARCHIVE_PASSWORD"] = "O arquivo compactado tem senha. O Roadie não extrai arquivos protegidos.",
        ["ARCHIVE_TOO_LARGE"] = "O arquivo compactado é grande demais.",
        ["ARCHIVE_TOO_MANY_FILES"] = "O arquivo compactado tem arquivos demais.",
        ["ARCHIVE_BOMB"] = "O arquivo compactado parece uma bomba de compressão e foi recusado.",
        ["NO_SONGS_FOUND"] = "Nenhuma música reconhecida no arquivo.",
        ["DANGEROUS_CONTENT"] = "O arquivo contém executáveis ou scripts e foi para a quarentena.",
        ["INVALID_SONG"] = "A música está incompleta ou inválida.",
        ["DOWNLOAD_FAILED"] = "O download falhou.",
        ["DOWNLOAD_INTERRUPTED"] = "O download foi interrompido quando o Roadie fechou. Baixe de novo pela Loja.",
        ["LIBRARY_NOT_CONFIGURED"] = "A pasta da biblioteca ainda não foi configurada.",
        ["INSTALL_FAILED"] = "Falha ao copiar a música para a biblioteca.",
        ["INTERNAL_ERROR"] = "Erro interno. Veja os detalhes do job.",
    };

    public static string Describe(string? code) =>
        code is not null && Messages.TryGetValue(code, out var message) ? message : "Erro desconhecido.";

    /// <summary>Falhas em que vale oferecer "Instalar como CON" (RF-CNV-010).</summary>
    public static bool AllowsConFallback(string? code) =>
        code is MidiInvalid or AudioDecodeFailed or Timeout or EngineCrash or EngineMissing or "INTERNAL_ERROR";
}
