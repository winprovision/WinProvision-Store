using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using WinProvision.Contracts.Provisioning;
using WinProvision.Gui.Shared.Models;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Features.Setup;

public enum SetupItemState { Waiting, Running, Retrying, Done, Failed }

public enum SetupStepState { Waiting, InProgress, Completed, Failed }

/// <summary>Um item da tela. Quem muda o estado chama <see cref="Changed"/>.</summary>
public sealed class SetupItem(string key, string name, string group, string provider, string? version) : ObservableObject
{
    /// <summary>Tentativas por item no <c>collection apply</c>: a primeira e mais duas.</summary>
    private const int Attempts = 3;

    public string Key { get; } = key;
    public string Name { get; set; } = name;
    public string Group { get; } = group;
    public SetupItemState State { get; set; }
    public int? Percentage { get; set; }
    public int Attempt { get; set; }
    public string? Message { get; set; }
    public bool IsOffline { get; set; }
    public Bitmap? Icon { get; set; }
    internal bool IconRequested { get; set; }

    public string ProviderId => provider;
    public string PackageId => Key.Split('|', 2) is [_, var id] ? id : Key;
    internal bool IsOffice => provider == "office";
    internal bool IsFinal => State is SetupItemState.Done or SetupItemState.Failed;

    internal int Order => Group switch
    {
        AppCollectionGroup.Preparation => 0,
        AppCollectionGroup.Settings => 1,
        _ => IsOffice ? 3 : 2,
    };

    /// <summary>A descrição de um ajuste vem em minúscula ("ajustar a barra de tarefas").</summary>
    public string Title => Name.Length > 0 && Group == AppCollectionGroup.Settings ? char.ToUpperInvariant(Name[0]) + Name[1..] : Name;

    /// <summary>Sem internet, o que não terminou aparece como "Aguardando", sem porcentagem.</summary>
    private SetupItemState Shown => IsOffline && !IsFinal ? SetupItemState.Waiting : State;

    public bool IsWaiting => Shown == SetupItemState.Waiting;
    public bool IsRunning => Shown == SetupItemState.Running;
    public bool IsRetrying => Shown == SetupItemState.Retrying;
    public bool IsDone => Shown == SetupItemState.Done;
    public bool IsFailed => Shown == SetupItemState.Failed;
    public bool HasPercentage => IsRunning && Percentage is not null;
    public int BarValue => Percentage ?? 0;
    public bool HasIcon => Icon is not null;
    public bool HasGlyph => Icon is null;

    public string Glyph => IsOffice ? "icon:profile.office"
        : Group == AppCollectionGroup.Settings ? "icon:brand.windows" : "icon:object.package";

    public string StatusIcon => Shown switch
    {
        SetupItemState.Running => "icon:status.processing",
        SetupItemState.Retrying => "icon:action.repeat",
        SetupItemState.Done => "icon:status.success",
        SetupItemState.Failed => "icon:status.error",
        _ => "icon:status.pending",
    };

    public string StatusText => Shown switch
    {
        SetupItemState.Running => Localizer.T("In progress"),
        SetupItemState.Retrying => Localizer.T("Trying again"),
        SetupItemState.Done => Localizer.T("Completed"),
        SetupItemState.Failed => Localizer.T("Failed"),
        _ => Localizer.T("Waiting"),
    };

    public string Subtitle => Shown switch
    {
        SetupItemState.Retrying => string.Format(Localizer.T("Attempt {0} of {1}"), Attempt, Attempts),
        SetupItemState.Running when Group == AppCollectionGroup.Settings => Localizer.T("Applying the setting"),
        SetupItemState.Running when Key.Length == 0 => Localizer.T("Please wait"),
        SetupItemState.Running when Percentage is { } value => string.Format(Localizer.T("Installing package · {0}%"), value),
        SetupItemState.Running => Localizer.T("Installing package"),
        _ when Message is { Length: > 0 } message => message,
        SetupItemState.Failed => Localizer.T("This item failed to install"),
        _ => Description,
    };

    private string Description => this switch
    {
        _ when IsOffice => Localizer.T("Productivity suite"),
        { Group: AppCollectionGroup.Settings } => Localizer.T("Windows setting"),
        { Group: AppCollectionGroup.Preparation } => Localizer.T("Preparing the computer"),
        _ => string.IsNullOrWhiteSpace(version)
            ? ProviderDisplayNames.For(provider)
            : $"{ProviderDisplayNames.For(provider)} · v{version}",
    };

    internal void Changed() => OnPropertyChanged(string.Empty);
}

/// <summary>Uma etapa da lista à esquerda. Etapa vazia fica oculta.</summary>
public sealed class SetupStep(string id, string name, string glyph) : ObservableObject
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public string Glyph { get; } = glyph;
    public bool IsVisible { get; private set; }
    public bool IsCurrent { get; private set; }
    public SetupStepState State { get; private set; }

    public bool IsWaiting => State == SetupStepState.Waiting;
    public bool IsRunning => State == SetupStepState.InProgress;
    public bool IsDone => State == SetupStepState.Completed;
    public bool IsFailed => State == SetupStepState.Failed;

    public string StatusText => State switch
    {
        SetupStepState.InProgress => Localizer.T("In progress"),
        SetupStepState.Completed => Localizer.T("Stage completed"),
        SetupStepState.Failed => Localizer.T("With failures"),
        _ => Localizer.T("Waiting"),
    };

    internal void Update(bool visible, SetupStepState state, bool current)
    {
        IsVisible = visible;
        State = state;
        IsCurrent = current;
        OnPropertyChanged(string.Empty);
    }
}
