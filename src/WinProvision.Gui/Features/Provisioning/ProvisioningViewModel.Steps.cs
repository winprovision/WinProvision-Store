using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>Uma etapa do fluxo: concluída (check), ativa (linha azul) ou futura.</summary>
public sealed record ProvisioningStep(int Index, string Title, bool IsActive, bool IsDone, IRelayCommand Go)
{
    public bool IsPending => !IsActive && !IsDone;
}

/// <summary>
/// BLOCO-310: a jornada única de seis etapas. A página só escolhe qual etapa mostrar; cada etapa edita o seu pedaço do
/// perfil (v2) ou do <c>UnattendPlan</c>, sem que um conheça o outro.
/// </summary>
public sealed partial class ProvisioningViewModel
{
    public const int StepCount = 6;

    public const int StartStep = 0;
    public const int InstallStep = 1;
    public const int PersonalizationStep = 2;
    public const int SystemStep = 3;
    public const int SoftwareStep = 4;
    public const int ApplyStep = 5;

    public ObservableCollection<ProvisioningStep> Steps { get; } = [];

    [ObservableProperty] private int _stepIndex;

    public bool IsStartStep => StepIndex == StartStep;

    public bool IsInstallStep => StepIndex == InstallStep;

    public bool IsPersonalizationStep => StepIndex == PersonalizationStep;

    public bool IsSystemStep => StepIndex == SystemStep;

    public bool IsSoftwareStep => StepIndex == SoftwareStep;

    public bool IsApplyStep => StepIndex == ApplyStep;

    public bool CanGoPrevious => StepIndex > 0;

    public bool CanGoNext => StepIndex < StepCount - 1;

    /// <summary>Texto do botão primário: <c>Próximo: Instalação</c>.</summary>
    public string NextLabel => CanGoNext
        ? string.Format(Localizer.T("Next: {0}"), StepName(StepIndex + 1))
        : "";

    /// <summary>Nome curto da etapa, sem o número.</summary>
    public static string StepName(int index) => index switch
    {
        StartStep => Localizer.T("Start"),
        InstallStep => Localizer.T("Installation"),
        PersonalizationStep => Localizer.T("Personalization"),
        SystemStep => Localizer.T("System"),
        SoftwareStep => Localizer.T("Software"),
        _ => Localizer.T("Generate and apply"),
    };

    private void BuildSteps()
    {
        Steps.Clear();
        for (var i = 0; i < StepCount; i++)
        {
            var target = i;
            Steps.Add(new(i, $"{i + 1}. {StepName(i)}", i == StepIndex, i < StepIndex, new RelayCommand(() => GoToStep(target))));
        }
    }

    public void GoToStep(int index) => StepIndex = Math.Clamp(index, 0, StepCount - 1);

    [RelayCommand(CanExecute = nameof(CanGoPrevious))]
    private void PreviousStep() => GoToStep(StepIndex - 1);

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private void NextStep() => GoToStep(StepIndex + 1);

    partial void OnStepIndexChanged(int value)
    {
        // Outra execução (CLI, FirstLogon) pode ter acontecido desde a última leitura.
        if (value == ApplyStep)
            ShowHistory();

        // As miniaturas só são baixadas quando a etapa Personalização é aberta.
        if (value == PersonalizationStep)
            _ = LoadWallpaperGalleryAsync();

        foreach (var name in new[]
                 {
                     nameof(IsStartStep), nameof(IsInstallStep), nameof(IsPersonalizationStep), nameof(IsSystemStep),
                     nameof(IsSoftwareStep), nameof(IsApplyStep), nameof(CanGoPrevious), nameof(CanGoNext), nameof(NextLabel),
                 })
            OnPropertyChanged(name);

        BuildSteps();
        PreviousStepCommand.NotifyCanExecuteChanged();
        NextStepCommand.NotifyCanExecuteChanged();
    }
}
