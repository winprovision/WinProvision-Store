using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Diagnostics;

namespace WinProvision.Extensions.WinPe;

/// <summary>
/// Contexto JSON source-generated (NativeAOT, sem reflexão) em linha única para o protocolo do worker elevado WinPE.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    WriteIndented = false)]
[JsonSerializable(typeof(WinPeAutonomousMediaGenerationRequest))]
[JsonSerializable(typeof(WinPeAutonomousMediaGenerationResult))]
[JsonSerializable(typeof(WinPeWorkerEvent))]
public sealed partial class WinPeWorkerJsonContext : JsonSerializerContext
{
}

/// <summary>Serialização, validação de integridade e redação de segredos do protocolo do worker WinPE.</summary>
public static class WinPeWorkerProtocol
{
    public const int MaxRequestBytes = 2 * 1024 * 1024;

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public static byte[] SerializeRequestToUtf8Bytes(WinPeAutonomousMediaGenerationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return JsonSerializer.SerializeToUtf8Bytes(
            request,
            WinPeWorkerJsonContext.Default.WinPeAutonomousMediaGenerationRequest);
    }

    public static string ComputeSha256Hex(ReadOnlySpan<byte> bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    /// <summary>
    /// Confere o SHA-256 sobre os bytes lidos em tempo constante e só então desserializa o pedido.
    /// </summary>
    public static OperationResult<WinPeAutonomousMediaGenerationRequest> VerifyAndDeserializeRequest(
        ReadOnlySpan<byte> requestBytes,
        string expectedSha256Hex)
    {
        if (requestBytes.IsEmpty)
            return OperationResults.Fail<WinPeAutonomousMediaGenerationRequest>(
                OperationErrorCode.InvalidArgument,
                "O arquivo de pedido está vazio.");

        if (requestBytes.Length > MaxRequestBytes)
            return OperationResults.Fail<WinPeAutonomousMediaGenerationRequest>(
                OperationErrorCode.InvalidArgument,
                "O arquivo de pedido excede o tamanho máximo permitido.");

        if (!TryDecodeSha256Hex(expectedSha256Hex, out var expectedHash))
            return OperationResults.Fail<WinPeAutonomousMediaGenerationRequest>(
                OperationErrorCode.InvalidArgument,
                "O valor de --request-sha256 deve ser um hash SHA-256 hexadecimal válido (64 caracteres).");

        Span<byte> actualHash = stackalloc byte[32];
        SHA256.HashData(requestBytes, actualHash);
        if (!CryptographicOperations.FixedTimeEquals(actualHash, expectedHash))
        {
            return OperationResults.Fail<WinPeAutonomousMediaGenerationRequest>(
                OperationErrorCode.HashMismatch,
                "O SHA-256 do arquivo de pedido não confere com --request-sha256; execução abortada antes da desserialização.");
        }

        try
        {
            var json = Utf8NoBom.GetString(requestBytes).TrimStart('\uFEFF');
            var parsed = JsonSerializer.Deserialize(
                json,
                WinPeWorkerJsonContext.Default.WinPeAutonomousMediaGenerationRequest);
            return parsed is null
                ? OperationResults.Fail<WinPeAutonomousMediaGenerationRequest>(
                    OperationErrorCode.InvalidArgument,
                    "O arquivo de pedido não pôde ser desserializado.")
                : OperationResults.Ok(parsed);
        }
        catch (JsonException ex)
        {
            return OperationResults.Fail<WinPeAutonomousMediaGenerationRequest>(
                OperationErrorCode.InvalidArgument,
                $"JSON de pedido inválido ou com campo desconhecido em '{ex.Path}' (linha {ex.LineNumber + 1}).");
        }
    }

    public static string FormatEvent(WinPeWorkerEvent workerEvent)
    {
        ArgumentNullException.ThrowIfNull(workerEvent);
        return JsonSerializer.Serialize(workerEvent, WinPeWorkerJsonContext.Default.WinPeWorkerEvent);
    }

    public static WinPeWorkerEvent? TryParseEvent(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return null;

        var trimmed = line.Trim();
        if (!trimmed.StartsWith('{'))
            return null;

        try
        {
            return JsonSerializer.Deserialize(trimmed, WinPeWorkerJsonContext.Default.WinPeWorkerEvent);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Remove padrões de segredos e ocorrências literais de senhas de proxy/SMB antes de emitir saída ou log.</summary>
    public static string? SanitizeOutputText(string? text, WinPeAutonomousMediaGenerationRequest? request = null)
    {
        if (string.IsNullOrEmpty(text))
            return text;

        var sanitized = text;
        if (request?.Config is { } config)
        {
            sanitized = RedactLiteral(sanitized, config.Network?.Proxy?.Password);
            sanitized = RedactLiteral(sanitized, config.Ffu?.Destination?.Password);
        }

        return LogSanitizer.Sanitize(sanitized);
    }

    private static string RedactLiteral(string text, string? secret) =>
        string.IsNullOrEmpty(secret)
            ? text
            : text.Replace(secret, LogSanitizer.Redacted, StringComparison.Ordinal);

    private static bool TryDecodeSha256Hex(string? hex, out byte[] decoded)
    {
        decoded = [];
        if (string.IsNullOrWhiteSpace(hex))
            return false;

        var trimmed = hex.Trim();
        if (trimmed.Length != 64)
            return false;

        try
        {
            decoded = Convert.FromHexString(trimmed);
            return decoded.Length == 32;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
