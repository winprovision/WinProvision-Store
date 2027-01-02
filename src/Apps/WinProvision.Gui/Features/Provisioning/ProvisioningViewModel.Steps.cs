using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Profile;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>Uma etapa do fluxo: concluída (check), ativa (linha azul) ou futura.</summary>
public sealed record ProvisioningStep(int Index, string Title, bool IsActive, bool IsDone, IRelayCommand Go)
{
    public bool IsPending => !IsActive && !IsDone;
}

/// <summary>Uma linha do checklist da Etapa 5; <see cref="IsOk"/> só é verdadeiro quando a parte está realmente configurada.</summary>
public sealed record ReadinessItem(string Text, bool IsOk)
{
    public string Glyph => IsOk ? "✓" : "○";

    public string Color => IsOk ? "#3E9B54" : "#C9871F";
}

/// <summary>
/// BLOCO-310/349/671/714: as etapas da aba Configurações. A página só escolhe qual etapa mostrar; cada etapa edita o seu pedaço do
/// perfil (v2). O <c>UnattendPlan</c> é editado na aba Windows.
/// </summary>
public sealed partial class ProvisioningViewModel
{
    // ---- Sub-abas de Configurações ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSystemSection), nameof(IsTweaksSection), nameof(IsThemeSection), nameof(IsTaskbarSection),
        nameof(IsGeneralSection), nameof(IsAppearanceSection))]
    private int _settingsSection;

    public bool IsSystemSection => SettingsSection == 0;

    public bool IsTweaksSection => SettingsSection == 1;

    public bool IsThemeSection => SettingsSection == 2;

    public bool IsTaskbarSection => SettingsSection == 3;

    public bool IsGeneralSection => IsSystemSection || IsTweaksSection;

    public bool IsAppearanceSection => IsThemeSection || IsTaskbarSection;

    public const int StepCount = 4;

    public const int ProfilesStep = 0;
    public const int SystemStep = 1;
    public const int PersonalizationStep = 2;
    public const int ApplyStep = 3;

    public ObservableCollection<ProvisioningStep> Steps { get; } = [];

    [ObservableProperty] private int _stepIndex;

    public bool IsStartStep => StepIndex == ProfilesStep;

    public bool IsPersonalizationStep => StepIndex == PersonalizationStep;

    public bool IsSystemStep => StepIndex == SystemStep;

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
        SystemStep => Localizer.T("System and Privacy"),
        PersonalizationStep => Localizer.T("Personalization"),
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

    // ---- Etapa 5: o que está pronto, refletindo o estado real das três seções técnicas ----

    public IReadOnlyList<ReadinessItem> Readiness
    {
        get
        {
            var profile = SelectedProfile.Profile;
            var appearance = profile.Appearance;
            return
            [
                new(Localizer.T("Installation (autounattend.xml)"), !HasUnattendProblem()),
                new(Localizer.T("System and Privacy"), ProvisioningProfileValidator.Validate(profile).Count == 0),
                new(Localizer.T("Personalization"), appearance.Theme is not null || appearance.Wallpaper is not null || appearance.Taskbar is not null
                    || ChangesStartMenu(appearance) || appearance.DesktopIcons is not null || appearance.VisualEffects is not null
                    || ChangesLockScreen(appearance)),
            ];
        }
    }

    private bool HasUnattendProblem() => Unattend.Problems.Count > 0;

    /// <summary>Carrega a galeria de papéis de parede e o histórico recente quando a aba Configurações é aberta.</summary>
    public void OnEnterSettingsTab()
    {
        ShowHistory();
        _ = LoadWallpaperGalleryAsync();
    }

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
                     nameof(Readiness), nameof(ReviewCards), nameof(ReviewAlerts), nameof(HasReviewAlerts),
                     nameof(IsStartStep), nameof(IsPersonalizationStep), nameof(IsSystemStep),
                     nameof(IsApplyStep), nameof(CanGoPrevious), nameof(CanGoNext), nameof(NextLabel),
                 })
            OnPropertyChanged(name);

        BuildSteps();
        PreviousStepCommand.NotifyCanExecuteChanged();
        NextStepCommand.NotifyCanExecuteChanged();
    }
}
