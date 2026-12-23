using System.Text.Json;
using System.Text.Json.Serialization;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;

namespace WinProvision.Providers.WinGet.ComInstaller;

public enum ComAction
{
    Install = 0,
    Upgrade = 1,
    Uninstall = 2
}

/// <summary>Pedido de uma operação COM. Atravessa a fronteira de elevação, por isso é validado dos dois lados.</summary>
public sealed record ComOperationRequest(
    ComAction Action,
    string PackageId,
    string? Version = null,
    PackageScope Scope = PackageScope.Default,
    bool Silent = true,
    bool Force = false,
    string? InstallLocation = null)
{
    public bool IsValid() =>
        Enum.IsDefined(Action) && Enum.IsDefined(Scope)
        && PackageId is { Length: > 0 and <= 256 } && char.IsLetterOrDigit(PackageId[0])
        && PackageId.All(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '-' or '+')
        && (Version is null || (Version.Length <= 128 && !Version.Any(char.IsControl)))
        && (InstallLocation is null || (InstallLocation.Length <= 4096 && Path.IsPathFullyQualified(InstallLocation)
            && !InstallLocation.Any(char.IsControl)));
}

/// <summary>
/// Desfecho de uma operação COM. Com <see cref="InstallerStarted"/> verdadeiro, nenhum outro meio pode ser tentado.
/// </summary>
public sealed record ComOperationOutcome(OperationResult Result, bool InstallerStarted)
{
    /// <summary>Só é seguro cair na CLI quando o instalador comprovadamente não começou.</summary>
    public bool CanFallback =>
        !InstallerStarted && !Result.IsSuccess && Result.Status == OperationStatus.Failed;
}

/// <summary>Uma linha da saída do worker elevado.</summary>
public sealed record ComWorkerMessage(
    OperationProgress? Progress = null,
    OperationResult? Result = null,
    bool InstallerStarted = false);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ComOperationRequest))]
[JsonSerializable(typeof(ComWorkerMessage))]
internal sealed partial class ComJsonContext : JsonSerializerContext;

/// <summary>Protocolo versionado entre o processo sem elevação e o worker.</summary>
public static class ElevatedComProtocol
{
    public const string Command = "--internal-winget-com-v1";
    public const string ReadyMarker = "WINPROVISION-COM-READY-1";
    public const string MessagePrefix = "WINPROVISION-COM-1:";
    public const string CancelEventPrefix = @"Local\WinProvision.WinGetCom.";

    public static string Encode(ComOperationRequest request) =>
        Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(request, ComJsonContext.Default.ComOperationRequest));

    /// <summary>Nulo quando o texto não é um pedido válido.</summary>
    public static ComOperationRequest? Decode(string encoded)
    {
        if (encoded is not { Length: > 0 and <= 16384 })
            return null;

        try
        {
            var request = JsonSerializer.Deserialize(Convert.FromBase64String(encoded), ComJsonContext.Default.ComOperationRequest);
            return request?.IsValid() == true ? request : null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return null;
        }
    }

    public static string Format(ComWorkerMessage message) =>
        MessagePrefix + JsonSerializer.Serialize(message, ComJsonContext.Default.ComWorkerMessage);

    public static ComWorkerMessage? Parse(string line)
    {
        if (!line.StartsWith(MessagePrefix, StringComparison.Ordinal))
            return null;

        try
        {
            return JsonSerializer.Deserialize(line.AsSpan(MessagePrefix.Length), ComJsonContext.Default.ComWorkerMessage);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
