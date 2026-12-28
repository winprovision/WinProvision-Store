using System.Text.Json;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;

namespace WinProvision.Extensions.WinPe;

/// <summary>Lê o <c>pe-ui-profile.json</c> da mídia. Um arquivo ruim nunca impede a instalação.</summary>
public static class WinPeUiProfileLoader
{
    public static (WinPeUiProfile Profile, string? Warning) LoadOrDefault(string mediaRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaRoot);
        var path = Path.Combine(mediaRoot, WinPeUiProfile.RelativePath);
        try
        {
            if (!File.Exists(path))
                return (new WinPeUiProfile(), null);

            if (new FileInfo(path).Length > WinPeConfigSerializer.MaxBytes)
                return (new WinPeUiProfile(), $"'{path}' excede o tamanho máximo; usando o perfil padrão.");

            var parsed = Parse(File.ReadAllText(path));
            return parsed.IsSuccess
                ? (parsed.Value!, null)
                : (new WinPeUiProfile(), $"{parsed.Message} Usando o perfil padrão.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (new WinPeUiProfile(), $"Não foi possível ler '{path}': {ex.Message}. Usando o perfil padrão.");
        }
    }

    public static OperationResult<WinPeUiProfile> Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        WinPeUiProfile? profile;
        try
        {
            profile = JsonSerializer.Deserialize(json.TrimStart('\uFEFF'), WinPeConfigJsonContext.Default.WinPeUiProfile);
        }
        catch (JsonException ex)
        {
            return Invalid($"pe-ui-profile.json inválido ou com campo desconhecido em '{ex.Path}' (linha {ex.LineNumber + 1}).");
        }

        if (profile is null || profile.SchemaVersion != WinPeUiProfile.CurrentSchemaVersion)
            return Invalid("pe-ui-profile.json vazio ou com 'schemaVersion' desconhecida.");

        if (profile.Editions is not { Count: > 0 }
            || profile.Editions.Any(e => e is null || string.IsNullOrWhiteSpace(e.Id) || string.IsNullOrWhiteSpace(e.Label)))
            return Invalid("pe-ui-profile.json precisa de ao menos uma edição, todas com 'id' e 'label'.");

        if (profile.Steps is not { } steps
            || new[] { steps.System, steps.Disk, steps.Extras, steps.Review, steps.Install }.Any(string.IsNullOrWhiteSpace))
            return Invalid("pe-ui-profile.json tem um nome de etapa vazio.");

        var review = (profile.ReviewLeft ?? []).Concat(profile.ReviewRight ?? []).ToList();

        // Quem vai apagar precisa ver o que será apagado: esses campos não podem ser escondidos.
        foreach (var required in new[] { WinPeUiReviewField.OsDisk, WinPeUiReviewField.WipedDisks })
        {
            if (!review.Any(r => r is not null && r.Field == required && r.When == WinPeUiCondition.Always))
                return Invalid($"pe-ui-profile.json precisa mostrar sempre o campo '{required}' na revisão.");
        }

        return OperationResults.Ok(profile);
    }

    public static bool IsVisible(WinPeUiCondition condition, WinPeAutonomousConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return condition switch
        {
            WinPeUiCondition.FfuEnabled => config.Ffu.Enabled,
            WinPeUiCondition.OemEnabled => config.Oem.Enabled,
            WinPeUiCondition.DriversPresent => !string.IsNullOrWhiteSpace(config.Drivers.RelativePath),
            WinPeUiCondition.DownloadImage => config.Image.Source == WinPeImageSource.DownloadEsd,
            _ => true,
        };
    }

    private static OperationResult<WinPeUiProfile> Invalid(string message) =>
        OperationResults.Fail<WinPeUiProfile>(OperationErrorCode.InvalidArgument, message);
}
