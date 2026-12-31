using System.Text.Json;
using System.Text.Json.Serialization;
using WinProvision.Contracts.Operations;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>Contexto source-generated. Campos desconhecidos são recusados para não ignorar configuração digitada errada.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    WriteIndented = true)]
[JsonSerializable(typeof(ProvisioningProfile))]
public sealed partial class ProvisioningProfileJsonContext : JsonSerializerContext
{
}

public static class ProvisioningProfileSerializer
{
    public const int MaxBytes = 1024 * 1024;

    public static string Serialize(ProvisioningProfile profile) =>
        JsonSerializer.Serialize(profile, ProvisioningProfileJsonContext.Default.ProvisioningProfile);

    /// <summary>Lê e valida um <c>profile.json</c>.</summary>
    public static OperationResult<ProvisioningProfile> Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (json.Length > MaxBytes)
            return Invalid("o perfil é grande demais.");

        ProvisioningProfile? profile;
        try
        {
            // Antes do resto: um perfil antigo tem campos que não existem mais e viraria "campo desconhecido".
            if (HasOtherSchemaVersion(json.TrimStart('\uFEFF')))
                return Invalid(ProvisioningProfileValidator.UnsupportedVersionMessage);
            profile = JsonSerializer.Deserialize(json.TrimStart('\uFEFF'), ProvisioningProfileJsonContext.Default.ProvisioningProfile);
        }
        catch (JsonException ex)
        {
            // Só a posição: a mensagem do parser pode repetir trechos do conteúdo.
            return Invalid($"JSON inválido ou com campo desconhecido em '{ex.Path}' (linha {ex.LineNumber + 1}).");
        }

        if (profile is null)
            return Invalid("o perfil está vazio.");

        // "appearance": null no JSON viraria uma seção nula; o restante do código espera os dois grupos.
        profile.Appearance ??= new();
        profile.System ??= new();
        var errors = ProvisioningProfileValidator.Validate(profile);
        return errors.Count == 0 ? OperationResults.Ok(profile) : Invalid(string.Join(" ", errors));
    }

    private static bool HasOtherSchemaVersion(string json)
    {
        using var document = JsonDocument.Parse(json,
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        return document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.EnumerateObject().Any(property =>
                property.Name.Equals("schemaVersion", StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind == JsonValueKind.Number
                && !(property.Value.TryGetInt32(out var version) && version == ProvisioningProfile.CurrentSchemaVersion));
    }

    private static OperationResult<ProvisioningProfile> Invalid(string message) =>
        OperationResults.Fail<ProvisioningProfile>(OperationErrorCode.InvalidArgument, message);
}
