using System.Text.Json.Serialization;

namespace WinProvision.Providers.Provisioning.Profile;

[JsonConverter(typeof(JsonStringEnumConverter<ProvisioningStepStatus>))]
public enum ProvisioningStepStatus { Applied, Skipped, Failed }

public sealed record ProvisioningStep(string Name, ProvisioningStepStatus Status, string Message, long DurationMs)
{
    /// <summary>A etapa terminou sem falha, mas não fez tudo o que o perfil pediu.</summary>
    public bool Warning { get; init; }

    /// <summary>A etapa só termina de valer depois de reiniciar.</summary>
    public bool NeedsReboot { get; init; }

    /// <summary>A etapa não foi concluída porque faltou rede: continua pendente.</summary>
    public bool NeedsNetwork { get; init; }
}

/// <summary>
/// Como o <c>collection apply</c> acompanha um perfil: o que já foi concluído numa execução anterior, quantas novas
/// tentativas cada etapa tem e o aviso de começo e fim de cada uma. Etapas que o perfil não pede não avisam.
/// </summary>
public sealed record ProvisioningRunHooks
{
    public Func<string, bool> IsDone { get; init; } = static _ => false;

    public int Retries { get; init; }

    public Func<CancellationToken, Task> Delay { get; init; } = static _ => Task.CompletedTask;

    /// <summary>Recebe o nome e a descrição da etapa que vai começar.</summary>
    public Action<string, string> Starting { get; init; } = static (_, _) => { };

    /// <summary>
    /// Só com <c>dryRun</c>: recebe o nome e a descrição de cada etapa que o perfil pede, sem aplicar nem escrever no log.
    /// </summary>
    public Action<string, string>? Planned { get; init; }

    /// <summary>Recebe a etapa terminada e a descrição dela.</summary>
    public Action<ProvisioningStep, string> Finished { get; init; } = static (_, _) => { };
}

public sealed record ProvisioningReport(bool DryRun, IReadOnlyList<ProvisioningStep> Steps)
{
    public bool Succeeded => Steps.All(step => step.Status != ProvisioningStepStatus.Failed);

    public bool HasWarnings => Steps.Any(step => step.Warning);
}
