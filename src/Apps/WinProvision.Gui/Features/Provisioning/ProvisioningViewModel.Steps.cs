using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Unattend;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>Uma etapa do fluxo: concluída (check), ativa (linha azul) ou futura.</summary>
public sealed record ProvisioningStep(int Index, string Title, bool IsActive, bool IsDone, IRelayCommand Go)
{
    public bool IsPending => !IsActive && !IsDone;
}

/// <summary>Uma linha do checklist da Etapa 7; <see cref="IsOk"/> só é verdadeiro quando a parte está realmente configurada.</summary>
public sealed record ReadinessItem(string Text, bool IsOk)
{
    public string Glyph => IsOk ? "✓" : "○";

    public string Color => IsOk ? "#3E9B54" : "#C9871F";
}

/// <summary>
/// BLOCO-310/349: a jornada única de sete etapas. A página só escolhe qual etapa mostrar; cada etapa edita o seu pedaço do
/// perfil (v2) ou do <c>UnattendPlan</c>, sem que um conheça o outro.
/// </summary>
public sealed partial class ProvisioningViewModel
{
    public const int StepCount = 7;

    public const int ProfilesStep = 0;
    public const int InstallStep = 1;
    public const int DiskStep = 2;
    public const int SystemStep = 3;
    public const int PersonalizationStep = 4;
    public const int SoftwareStep = 5;
    public const int ApplyStep = 6;

    public ObservableCollection<ProvisioningStep> Steps { get; } = [];

    [ObservableProperty] private int _stepIndex;

    public bool IsStartStep => StepIndex == ProfilesStep;

    public bool IsInstallStep => StepIndex == InstallStep;

    public bool IsDiskStep => StepIndex == DiskStep;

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
        ProfilesStep => Localizer.T("Profiles"),
        InstallStep => Localizer.T("Installation"),
        DiskStep => Localizer.T("Disk and WinPE"),
        SystemStep => Localizer.T("System and Privacy"),
        PersonalizationStep => Localizer.T("Personalization"),
        SoftwareStep => Localizer.T("Software and Office"),
        _ => Localizer.T("Review and apply"),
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

    // ---- Etapa 7: o que está pronto, refletindo o estado real das cinco seções técnicas ----

    public IReadOnlyList<ReadinessItem> Readiness
    {
        get
        {
            var profile = SelectedProfile.Profile;
            var appearance = profile.Appearance;
            var apps = profile.Software.Packages.Count;
            return
            [
                new(Localizer.T("Installation (autounattend.xml)"), !HasUnattendProblem(UnattendSection.General, UnattendSection.Accounts, UnattendSection.File)),
                new(Localizer.T("Disk and WinPE"), !HasUnattendProblem(UnattendSection.Disk)),
                new(Localizer.T("System and Privacy"), !HasUnattendProblem(UnattendSection.System)),
                new(Localizer.T("Personalization"), appearance.Theme is not null || appearance.Wallpaper is not null || appearance.Taskbar is not null),
                new(Localizer.T("Software and Office"), apps > 0 || profile.Software.Office is not null),
            ];
        }
    }

    private bool HasUnattendProblem(params UnattendSection[] sections) =>
        Unattend.Problems.Any(problem => problem.Tab is { } tab
            ? sections.Contains((UnattendSection)tab)
            : sections.Contains(UnattendSection.File));

    public bool IsReady => Readiness.All(item => item.IsOk);

    public string ReadyTitle => IsReady ? Localizer.T("Ready to provision") : Localizer.T("Almost ready to provision");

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
                     nameof(Readiness), nameof(IsReady), nameof(ReadyTitle), nameof(ReviewCards), nameof(ReviewAlerts), nameof(HasReviewAlerts),
                     nameof(IsStartStep), nameof(IsInstallStep), nameof(IsDiskStep), nameof(IsPersonalizationStep), nameof(IsSystemStep),
                     nameof(IsSoftwareStep), nameof(IsApplyStep), nameof(CanGoPrevious), nameof(CanGoNext), nameof(NextLabel),
                 })
            OnPropertyChanged(name);

        BuildSteps();
        PreviousStepCommand.NotifyCanExecuteChanged();
        NextStepCommand.NotifyCanExecuteChanged();
    }
}
