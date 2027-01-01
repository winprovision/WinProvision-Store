using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinProvision.Contracts.Provisioning;
using WinProvision.Core.Ipc;
using WinProvision.Gui.Shared.Models;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Features.Setup;

public enum SetupOutcome { Running, Succeeded, RestartPending, Failed, Stopped, NotAdministrator }

/// <summary>
/// Estado da tela do primeiro logon, montado só com as mensagens do <c>collection apply</c>
/// (<see cref="CollectionProgressChannel"/>). A tela não instala nada: os botões pedem a ação a quem a abriu.
/// </summary>
public sealed partial class SetupScreenViewModel : ObservableObject
{
    private const string Summary = "summary";
    private readonly List<SetupItem> _items = [];
    private SetupItem? _transient;
    private string _group = AppCollectionGroup.Preparation;
    private string? _profile;
    private string? _folder;
    private bool _reboot;
    private bool _resume;
    private bool _armed;

    public SetupScreenViewModel()
    {
        Steps =
        [
            new(AppCollectionGroup.Preparation, Localizer.T("Preparation"), "icon:action.repair"),
            new(AppCollectionGroup.Settings, Localizer.T("Settings"), "icon:action.settings"),
            new(AppCollectionGroup.Programs, Localizer.T("Programs"), "icon:nav.apps"),
            new(Summary, Localizer.T("Summary"), "icon:profile.checklist"),
        ];
        Refresh();
    }

    public IReadOnlyList<SetupStep> Steps { get; }

    /// <summary>Itens da etapa em andamento.</summary>
    public ObservableCollection<SetupItem> Cards { get; } = [];

    /// <summary>Lista de falhas do resumo.</summary>
    public ObservableCollection<SetupItem> Failures { get; } = [];

    // Ligações com o sistema, definidas pela janela (e trocadas nos testes).
    public Action<IReadOnlyList<string>>? RetryRequested { get; set; }
    public Action? RestartRequested { get; set; }
    public Action? SignOutRequested { get; set; }
    public Action? CloseRequested { get; set; }
    public Action? MinimizeRequested { get; set; }
    public Action<string>? LogRequested { get; set; }

    /// <summary>Ícone do pacote; nulo (ou sem resultado) deixa o ícone genérico.</summary>
    public Func<SetupItem, Task<Bitmap?>>? IconLoader { get; set; }

    public SetupOutcome Outcome { get; private set; }
    public bool IsOffline { get; private set; }
    public string? LogPath { get; private set; }

    /// <summary>Conferência de que o log existe (trocada nos testes).</summary>
    public Func<string, bool> LogExists { get; set; } = File.Exists;
    public bool CanViewLog => LogPath is { } path && LogExists(path);
    public IReadOnlyList<string>? RetryArguments { get; private set; }
    public string SystemText { get; set; } = "";

    /// <summary>O item que a tela mantém visível.</summary>
    public SetupItem? Current => Cards.FirstOrDefault(c => c.State is SetupItemState.Running or SetupItemState.Retrying);

    public string? ProfileText => _profile is { Length: > 0 } name ? string.Format(Localizer.T("Profile: {0}"), name) : null;
    public int Total => _items.Count;
    public int Completed => _items.Count(i => i.State == SetupItemState.Done);
    public int BarMaximum => Math.Max(Total, 1);
    public string ItemsText => Total == 0 || IsBusy ? "" : string.Format(Localizer.T("{0} of {1} items"), Completed, Total);

    /// <summary>Trabalho ainda fora da contagem com tudo o que é conhecido já concluído: a barra não pode parar cheia.</summary>
    public bool IsBusy => IsRunning && !IsOffline && _transient is not null && Completed == Total;

    public bool IsRunning => Outcome == SetupOutcome.Running;
    public bool IsAdministratorRequired => Outcome == SetupOutcome.NotAdministrator;
    public bool IsMain => !IsAdministratorRequired;
    public bool IsSummary => !IsRunning && !IsAdministratorRequired;
    public bool HasCards => IsRunning && Cards.Count > 0;
    public bool IsPreparing => IsRunning && Cards.Count == 0;

    public bool IsSuccess => Outcome == SetupOutcome.Succeeded;
    public bool IsRestartPending => Outcome == SetupOutcome.RestartPending;
    public bool HasFailures => Outcome is SetupOutcome.Failed or SetupOutcome.Stopped;
    public bool HasFailureList => Failures.Count > 0;
    public bool CanRetry => HasFailures && RetryArguments is not null;
    public bool CanRestart => IsRestartPending || (Outcome == SetupOutcome.Failed && _reboot);
    public bool CanConclude => IsSuccess || HasFailures;

    public string SummaryTitle => Outcome switch
    {
        SetupOutcome.Succeeded => Localizer.T("Your computer is ready."),
        SetupOutcome.RestartPending => Localizer.T("Restart to finish."),
        SetupOutcome.Stopped => Localizer.T("The installation stopped before finishing. See the log."),
        SetupOutcome.Failed => Failures.Count == 1
            ? Localizer.T("1 item failed.")
            : string.Format(Localizer.T("{0} items failed."), Failures.Count),
        _ => "",
    };

    public string? SummaryText => Outcome switch
    {
        SetupOutcome.Succeeded => Total switch
        {
            0 => null,
            1 => Localizer.T("The item was completed successfully."),
            _ => string.Format(Localizer.T("All {0} items were completed successfully."), Total),
        },
        SetupOutcome.RestartPending => Localizer.T("The settings were applied. Restart the computer to finish."),
        SetupOutcome.Failed when _resume => Localizer.T("It will be tried again at the next sign-in or when the network connects."),
        _ => null,
    };

    public string AdministratorText => _armed
        ? Localizer.T("WinProvision needs administrator permission to configure the system and install programs. The setup continues by itself when an administrator signs in.")
        : string.Format(Localizer.T("Nothing was installed. Sign in as an administrator and apply {0} in WinProvision Store, under Provisioning > Programs."), _folder);

    public void Handle(CollectionProgressMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        switch (message.Kind)
        {
            case CollectionProgressChannel.Plan:
                _profile = message.Name ?? _profile;
                LogPath = message.LogPath ?? LogPath;
                RetryArguments = message.Retry ?? RetryArguments;
                foreach (var planned in message.Items ?? [])
                {
                    if (Find(planned.Key) is null)
                        Add(new SetupItem(planned.Key, planned.Name, planned.Group, planned.Provider, planned.Version));
                }

                break;
            case CollectionProgressChannel.Working when message.WaitingForNetwork == true:
                // Vem antes de qualquer item da etapa que espera: a tela já passa para ela.
                _group = message.Group ?? _group;
                _transient = null;
                StopRunning();
                IsOffline = true;
                break;
            case CollectionProgressChannel.Working:
                Start(message);
                break;
            case CollectionProgressChannel.Online:
                IsOffline = false;
                break;
            case CollectionProgressChannel.Progress when message.Key is { } key && Find(key) is { } item:
                item.State = SetupItemState.Running;
                item.Percentage = message.Percentage;
                break;
            case CollectionProgressChannel.Retrying when message.Key is { } key && Find(key) is { } item:
                item.State = SetupItemState.Retrying;
                item.Percentage = null;
                item.Attempt = message.Attempt ?? 0;
                break;
            case CollectionProgressChannel.Item when message.Key is { } key:
                Finish(key, message);
                break;
            case CollectionProgressChannel.Administrator:
                _folder = message.Name;
                _armed = message.Resume;
                LogPath = message.LogPath;
                Outcome = SetupOutcome.NotAdministrator;
                break;
            case CollectionProgressChannel.Done:
                _reboot |= message.Reboot == true;
                _resume = message.Resume;
                LogPath = message.LogPath ?? LogPath;
                // O que o motor pulou sem avisar não entra na contagem como concluído.
                _items.RemoveAll(i => !i.IsFinal);
                End(_items.Any(i => i.State == SetupItemState.Failed) ? SetupOutcome.Failed
                    : _reboot ? SetupOutcome.RestartPending : SetupOutcome.Succeeded);
                break;
        }

        Refresh();
    }

    /// <summary>O canal fechou sem a mensagem de fim: a aplicação parou no meio.</summary>
    public void Disconnected()
    {
        if (!IsRunning)
            return;

        StopRunning();
        End(SetupOutcome.Stopped);
        Refresh();
    }

    /// <summary>"Tentar de novo": a execução nova manda a lista inteira; o reinício pendente continua valendo.</summary>
    public void BeginRetry()
    {
        _items.Clear();
        _transient = null;
        _group = AppCollectionGroup.Preparation;
        IsOffline = false;
        Outcome = SetupOutcome.Running;
        Refresh();
    }

    [RelayCommand]
    private void Retry()
    {
        if (RetryArguments is { } arguments)
            RetryRequested?.Invoke(arguments);
    }

    [RelayCommand]
    private void Restart() => RestartRequested?.Invoke();

    [RelayCommand]
    private void SignOut() => SignOutRequested?.Invoke();

    [RelayCommand]
    private void Conclude() => CloseRequested?.Invoke();

    [RelayCommand]
    private void Minimize() => MinimizeRequested?.Invoke();

    [RelayCommand]
    private void ViewLog()
    {
        if (LogPath is { } path)
            LogRequested?.Invoke(path);
    }

    private void End(SetupOutcome outcome)
    {
        _transient = null;
        IsOffline = false;
        Outcome = outcome;
    }

    private SetupItem? Find(string key) => _items.FirstOrDefault(i => string.Equals(i.Key, key, StringComparison.OrdinalIgnoreCase));

    private void Add(SetupItem item)
    {
        // A ordem é a da aplicação: preparação, configurações, programas e o Office por último.
        var index = _items.FindIndex(i => i.Order > item.Order);
        _items.Insert(index < 0 ? _items.Count : index, item);
    }

    private void Start(CollectionProgressMessage message)
    {
        _transient = null;
        // Se algo começou, a espera da internet acabou, mesmo sem ela ter voltado (ZIP offline).
        IsOffline = false;
        _group = message.Group ?? AppCollectionGroup.Programs;
        // Uma etapa que esperava a internet ficou para depois.
        StopRunning();

        if (message.Key is { } key && Find(key) is { } item)
        {
            item.State = SetupItemState.Running;
            item.Percentage = null;
            item.Attempt = 0;
        }
        else if (message.Name is { } name)
        {
            // Fora da contagem: preparação de um gerenciador, dependência ou o lote dos novos usuários.
            var title = message.Key == CollectionProgressChannel.OfflineCheckKey ? Localizer.T("Checking the offline package") : name;
            _transient = new SetupItem("", title, _group, "", null) { State = SetupItemState.Running };
        }
    }

    private void StopRunning()
    {
        foreach (var item in _items.Where(i => i.State is SetupItemState.Running or SetupItemState.Retrying))
            item.State = SetupItemState.Waiting;
    }

    private void Finish(string key, CollectionProgressMessage message)
    {
        _transient = null;
        var item = Find(key);
        if (item is null)
        {
            Add(item = new SetupItem(key, message.Name ?? key, message.Group ?? AppCollectionGroup.Programs,
                key.Split('|', 2)[0], null));
        }

        if (message.Name is { Length: > 0 } name && item.Group == AppCollectionGroup.Settings)
            item.Name = name;
        item.State = message.Status == AppCollectionItemStatus.Failed ? SetupItemState.Failed : SetupItemState.Done;
        item.Message = item.State == SetupItemState.Failed || message.Warning == true ? message.Message : null;
        item.Percentage = null;
        _reboot |= message.Reboot == true;
    }

    private void Refresh()
    {
        foreach (var item in _items)
            item.IsOffline = IsOffline;
        if (_transient is not null)
            _transient.IsOffline = IsOffline;

        var cards = _items.Where(i => i.Group == _group).ToList();
        if (_transient is not null)
            cards.Add(_transient);
        Sync(Cards, IsRunning ? cards : []);
        Sync(Failures, _items.Where(i => i.State == SetupItemState.Failed).ToList());

        foreach (var step in Steps)
        {
            if (step.Id == Summary)
            {
                step.Update(true, Outcome switch
                {
                    SetupOutcome.Running => SetupStepState.Waiting,
                    SetupOutcome.Failed or SetupOutcome.Stopped => SetupStepState.Failed,
                    _ => SetupStepState.Completed,
                }, !IsRunning);
                continue;
            }

            var items = _items.Where(i => i.Group == step.Id).ToList();
            var current = IsRunning && _group == step.Id && (_transient is not null || items.Any(i => !i.IsFinal));
            var state = current ? SetupStepState.InProgress
                : items.Count == 0 || items.Any(i => !i.IsFinal) ? SetupStepState.Waiting
                : items.Any(i => i.State == SetupItemState.Failed) ? SetupStepState.Failed
                : SetupStepState.Completed;
            step.Update(items.Count > 0 || current, state, current);
        }

        foreach (var item in _items.Append(_transient).OfType<SetupItem>())
            item.Changed();
        foreach (var item in Cards.Concat(Failures))
            LoadIcon(item);
        OnPropertyChanged(string.Empty);
    }

    private static void Sync(ObservableCollection<SetupItem> target, List<SetupItem> source)
    {
        if (target.SequenceEqual(source))
            return;

        target.Clear();
        foreach (var item in source)
            target.Add(item);
    }

    private async void LoadIcon(SetupItem item)
    {
        if (IconLoader is not { } load || item.IconRequested || item.Group != AppCollectionGroup.Programs || item.Key.Length == 0
            || item.IsOffice || IsOffline)
        {
            return;
        }

        item.IconRequested = true;
        try
        {
            item.Icon = await load(item);
            item.Changed();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or OperationCanceledException)
        {
            // Fica o ícone genérico.
        }
    }
}
