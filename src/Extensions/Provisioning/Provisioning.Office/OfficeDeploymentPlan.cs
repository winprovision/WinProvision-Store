namespace WinProvision.Providers.Provisioning.Office;

/// <summary>
/// Produto instalado junto do principal (ex.: Visio, Project). Sem idiomas próprios, usa os do plano.
/// </summary>
public sealed record OfficeProduct(
    string ProductId,
    IReadOnlyList<string>? Languages = null,
    IReadOnlyList<string>? ExcludedApps = null,
    string? PidKey = null)
{
    public override string ToString() => $"OfficeProduct {{ ProductId = {ProductId} }}";
}

/// <summary>What to install. Languages and excluded apps are emitted as ODT <c>Language</c> / <c>ExcludeApp</c> entries.</summary>
public sealed record OfficeDeploymentPlan(
    string ProductId,
    IReadOnlyList<string> Languages,
    IReadOnlyList<string> ExcludedApps,
    string Channel = "Current",
    string Architecture = "64",
    bool RemoveMsi = false,
    bool UpdatesEnabled = true)
{
    public IReadOnlyList<OfficeProduct> AdditionalProducts { get; init; } = [];

    /// <summary>Build fixa (<c>16.0.x.y</c>); nulo instala a mais recente do canal.</summary>
    public string? Version { get; init; }

    public bool MigrateArch { get; init; }

    /// <summary>Pasta de origem offline ou de rede.</summary>
    public string? SourcePath { get; init; }

    public string? UpdateTargetVersion { get; init; }

    public string? UpdatePath { get; init; }

    /// <summary>Formato do ODT: <c>MM/dd/yyyy HH:mm</c>.</summary>
    public string? UpdateDeadline { get; init; }

    /// <summary><c>None</c> ou <c>Full</c>.</summary>
    public string DisplayLevel { get; init; } = "None";

    public bool ForceAppShutdown { get; init; }

    public bool PinIconsToTaskbar { get; init; }

    /// <summary><c>Off</c> ou <c>Standard</c>; nulo não emite <c>Logging</c>.</summary>
    public string? LoggingLevel { get; init; }

    public string? LoggingPath { get; init; }

    public bool SharedComputerLicensing { get; init; }

    public bool AutoActivate { get; init; }

    /// <summary>Chave do produto principal. Nunca deve ir para logs ou mensagens.</summary>
    public string? PidKey { get; init; }

    /// <summary>Produtos MSI preservados quando <see cref="RemoveMsi"/> está ligado (ex.: <c>InfoPath</c>).</summary>
    public IReadOnlyList<string> IgnoredMsiProducts { get; init; } = [];

    // O ToString gerado incluiria a chave do produto.
    public override string ToString() => $"OfficeDeploymentPlan {{ ProductId = {ProductId}, Channel = {Channel} }}";
}
