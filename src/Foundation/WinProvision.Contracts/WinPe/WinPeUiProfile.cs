using WinProvision.Contracts.Provisioning;

namespace WinProvision.Contracts.WinPe;

/// <summary>Quando um campo da revisão aparece.</summary>
public enum WinPeUiCondition
{
    Always,
    FfuEnabled,
    OemEnabled,
    DriversPresent,
    DownloadImage,
}

/// <summary>Campos que a tela de revisão sabe mostrar.</summary>
public enum WinPeUiReviewField
{
    System,
    Language,
    OsDisk,
    WipedDisks,
    KeptDisks,
    AnswerFile,
    Oem,
    Drivers,
    FfuBackup,
    FinalAction,
}

/// <summary>
/// <c>pe-ui-profile.json</c>: o que a interface do WinPE mostra. Arquivo opcional, em listas fechadas;
/// o que faltar usa o padrão embutido. Não muda o que o agente faz.
/// </summary>
public sealed class WinPeUiProfile
{
    public const string RelativePath = ProvisioningMediaLayout.WinPeUiProfileRelativePath;
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public WinPeUiStepTitles Steps { get; set; } = new();

    public List<WinPeUiEdition> Editions { get; set; } =
    [
        new() { Id = "Core", Label = "Home" },
        new() { Id = "CoreSingleLanguage", Label = "Home Single Language" },
        new() { Id = "Professional", Label = "Pro" },
        new() { Id = "ProfessionalEducation", Label = "Pro Education" },
        new() { Id = "ProfessionalWorkstation", Label = "Pro for Workstations" },
        new() { Id = "Education", Label = "Education" },
    ];

    public List<WinPeUiReviewEntry> ReviewLeft { get; set; } =
    [
        new() { Field = WinPeUiReviewField.System },
        new() { Field = WinPeUiReviewField.Language },
        new() { Field = WinPeUiReviewField.OsDisk },
        new() { Field = WinPeUiReviewField.WipedDisks },
        new() { Field = WinPeUiReviewField.KeptDisks },
    ];

    public List<WinPeUiReviewEntry> ReviewRight { get; set; } =
    [
        new() { Field = WinPeUiReviewField.AnswerFile },
        new() { Field = WinPeUiReviewField.Oem },
        new() { Field = WinPeUiReviewField.Drivers },
        new() { Field = WinPeUiReviewField.FfuBackup },
        new() { Field = WinPeUiReviewField.FinalAction },
    ];
}

/// <summary>Nomes das etapas na barra lateral do modo interativo.</summary>
public sealed class WinPeUiStepTitles
{
    public string System { get; set; } = "Sistema";
    public string Disk { get; set; } = "Disco";
    public string Extras { get; set; } = "Extras";
    public string Review { get; set; } = "Revisão";
    public string Install { get; set; } = "Instalação";
}

public sealed class WinPeUiEdition
{
    public string Id { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
}

public sealed class WinPeUiReviewEntry
{
    public WinPeUiReviewField Field { get; set; }
    public WinPeUiCondition When { get; set; } = WinPeUiCondition.Always;
}
