using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinProvision.Contracts.Sync;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>Uma etapa do fluxo: concluída (check), ativa (linha azul) ou futura.</summary>
public sealed record ProvisioningStep(int Index, string Title, bool IsActive, bool IsDone, IRelayCommand Go)
{
    public bool IsPending => !IsActive && !IsDone;
}

/// <summary>Uma linha do checklist da Etapa 6; <see cref="IsOk"/> só é verdadeiro quando a parte está realmente configurada.</summary>
public sealed record ReadinessItem(string Text, bool IsOk)
{
    public string Glyph => IsOk ? "✓" : "○";

    public string Color => IsOk ? "#3E9B54" : "#C9871F";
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

    // ---- Etapa 6: o que está pronto, refletindo o estado real ----

    public IReadOnlyList<ReadinessItem> Readiness
    {
        get
        {
            var profile = SelectedProfile.Profile;
            var appearance = profile.Appearance;
            var apps = profile.Software.Packages.Count;
            var synced = _sync?.State == CloudSyncState.Synced;
            return
            [
                new(Localizer.T("Installation (autounattend.xml)"), Unattend.IsXmlValid),
                new(Localizer.T("Personalization"), appearance.Theme is not null || appearance.Wallpaper is not null || appearance.Taskbar is not null),
                new(Localizer.T("System"), CountSystemSettings(profile.System) > 0),
                new(string.Format(Localizer.T(profile.Software.Office is null ? "{0} apps" : "{0} apps + Office"), apps),
                    apps > 0 || profile.Software.Office is not null),
                new(synced ? Localizer.T("Cloud synced") : Localizer.T("Cloud not synced"), synced),
            ];
        }
    }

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
                     nameof(Readiness), nameof(IsReady), nameof(ReadyTitle),
                     nameof(IsStartStep), nameof(IsInstallStep), nameof(IsPersonalizationStep), nameof(IsSystemStep),
                     nameof(IsSoftwareStep), nameof(IsApplyStep), nameof(CanGoPrevious), nameof(CanGoNext), nameof(NextLabel),
                 })
            OnPropertyChanged(name);

        BuildSteps();
        PreviousStepCommand.NotifyCanExecuteChanged();
        NextStepCommand.NotifyCanExecuteChanged();
    }
}
