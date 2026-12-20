using System.Text.Json;

namespace WinProvision.Cli.Commands;

internal enum ProfileFormat
{
    /// <summary>Formato não reconhecido; o analisador do perfil declarativo produz a mensagem de erro.</summary>
    Unknown,

    /// <summary>Receita antiga (<c>schemaVersion: 1</c>: tweaks, appxCleanup, office, packages), aplicada por fases.</summary>
    PhaseRecipe,

    /// <summary>Perfil declarativo (<c>schemaVersion: 2</c>: appearance, system, software).</summary>
    Declarative,
}

/// <summary>Distingue os dois formatos de perfil pelo <c>schemaVersion</c> do arquivo, sem deserializar o conteúdo.</summary>
internal static class ProfileFormatDetector
{
    public const int PhaseRecipeVersion = 1;
    public const int DeclarativeVersion = 2;

    public static ProfileFormat Detect(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using var document = JsonDocument.Parse(json.TrimStart('\uFEFF'),
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return ProfileFormat.Unknown;

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!property.NameEquals("schemaVersion") && !property.Name.Equals("schemaVersion", StringComparison.OrdinalIgnoreCase))
                    continue;
                return property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out var version)
                    ? version switch
                    {
                        PhaseRecipeVersion => ProfileFormat.PhaseRecipe,
                        DeclarativeVersion => ProfileFormat.Declarative,
                        _ => ProfileFormat.Unknown,
                    }
                    : ProfileFormat.Unknown;
            }

            return ProfileFormat.Unknown;
        }
        catch (JsonException)
        {
            return ProfileFormat.Unknown;
        }
    }
}
