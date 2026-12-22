using System.Text.Json.Serialization;

namespace WinProvision.Providers.Provisioning.Profile;

[JsonConverter(typeof(JsonStringEnumConverter<ProvisioningStepStatus>))]
public enum ProvisioningStepStatus { Applied, Skipped, Failed }

public sealed record ProvisioningStep(string Name, ProvisioningStepStatus Status, string Message, long DurationMs)
{
    /// <summary>A etapa terminou sem falha, mas não fez tudo o que o perfil pediu.</summary>
    public bool Warning { get; init; }
}

public sealed record ProvisioningReport(bool DryRun, IReadOnlyList<ProvisioningStep> Steps)
{
    public bool Succeeded => Steps.All(step => step.Status != ProvisioningStepStatus.Failed);

    public bool HasWarnings => Steps.Any(step => step.Warning);
}
