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
        // Programas e Office são do App (coleção e office.xml).
        if (profile.Software is { } software && (software.Packages is { Count: > 0 } || software.Office is not null))
            return Invalid("o perfil não instala mais programas nem o Office: use uma coleção de pacotes e o office.xml (collection apply).");
        profile.Software = null;
        var errors = ProvisioningProfileValidator.Validate(profile);
        return errors.Count == 0 ? OperationResults.Ok(profile) : Invalid(string.Join(" ", errors));
    }

    private static OperationResult<ProvisioningProfile> Invalid(string message) =>
        OperationResults.Fail<ProvisioningProfile>(OperationErrorCode.InvalidArgument, message);
}
