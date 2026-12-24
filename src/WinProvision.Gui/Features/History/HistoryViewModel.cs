// Porte adaptado de UniGetUI.Avalonia.ViewModels.Pages.LogPages.OperationHistoryListViewModel — Copyright (c) 2025 Martí Climent — MIT License.
// Origem: https://github.com/Devolutions/UniGetUI. Ver THIRD-PARTY-NOTICES.md (BLOCO-38).
using WinProvision.Platform.Localization;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinProvision.Gui.Shared.Controls;
using WinProvision.Gui.Shared.Models;
using WinProvision.Orchestration;
using WinProvision.Providers.Provisioning.Profile;

namespace WinProvision.Gui.Features.History;

/// <summary>Execução do Provisionamento exibida na aba dedicada da página Histórico.</summary>
public sealed record ProvisioningHistoryRow(
    ProvisioningRun Run, string Title, string When, string Duration, string Status, StatusBadgeSeverity Tone, IRelayCommand Select);

/// <summary>Valor de filtro (estado, tipo ou gerenciador). Chave vazia significa "todos".</summary>
public sealed record HistoryFilterOption(string Key, string Label)
{
    public override string ToString() => Label;
}

public sealed partial class HistoryViewModel : ObservableObject
{
    private const int MaxProvisioningLogLines = 200;

    private readonly OperationHistory _history;
    private readonly Func<IReadOnlyList<ProvisioningRun>> _readProvisioningRuns;
    private List<HistoryRowViewModel> _all = [];
    private string _filter = "";
    private bool _loading;
    private bool _provisioningRunsLoaded;

    public HistoryViewModel(OperationHistory history, OperationActions actions, Action<Action>? dispatch = null,
        Func<IReadOnlyList<ProvisioningRun>>? readProvisioningRuns = null)
    {
        ArgumentNullException.ThrowIfNull(history);
        _history = history;
        _readProvisioningRuns = readProvisioningRuns ?? (() => ProvisioningHistory.Read(ProvisioningLog.Default.Paths));
        Actions = actions;
        var post = dispatch ?? (action => action());
        StatusOptions =
        [
            new("", Localizer.T("All statuses (history)")), new("success", Localizer.T("Successful")), new("failed", Localizer.T("Failed")),
            new("cancelled", Localizer.T("Cancelled (history)")), new("reboot", Localizer.T("Restart required (history)")),
        ];
        KindOptions =
        [
            new("", Localizer.T("All types")), new("install", Localizer.T("Installation")), new("upgrade", Localizer.T("Update (history)")),
            new("uninstall", Localizer.T("Uninstallation")),
        ];
        _selectedStatus = StatusOptions[0];
        _selectedKind = KindOptions[0];
        _selectedManager = new("", Localizer.T("All managers"));
        _history.Changed += () => post(Load);
        Load();
    }

    public OperationActions Actions { get; }

    public ObservableCollection<HistoryRowViewModel> Entries { get; } = [];

    public ObservableCollection<ProvisioningHistoryRow> ProvisioningRuns { get; } = [];

    [ObservableProperty]
    private ProvisioningRun? _selectedProvisioningRun;

    public bool IsProvisioningHistoryEmpty => ProvisioningRuns.Count == 0;

    public bool HasSelectedProvisioningRun => SelectedProvisioningRun is not null;

    public string ProvisioningRunLog => SelectedProvisioningRun is null
        ? ""
        : string.Join(Environment.NewLine, SelectedProvisioningRun.Lines.TakeLast(MaxProvisioningLogLines).Select(ReadableProvisioningLine));

    partial void OnSelectedProvisioningRunChanged(ProvisioningRun? value)
    {
        OnPropertyChanged(nameof(HasSelectedProvisioningRun));
        OnPropertyChanged(nameof(ProvisioningRunLog));
    }

    public IReadOnlyList<HistoryFilterOption> StatusOptions { get; }

    public IReadOnlyList<HistoryFilterOption> KindOptions { get; }

    public ObservableCollection<HistoryFilterOption> ManagerOptions { get; } = [];

    [ObservableProperty]
    private HistoryFilterOption _selectedStatus;

    [ObservableProperty]
    private HistoryFilterOption _selectedKind;

    [ObservableProperty]
    private HistoryFilterOption _selectedManager;

    [ObservableProperty]
    private bool _isEmpty;

    [ObservableProperty]
    private string _emptyMessage = "";

    /// <summary>Aba "Log": a saída de todas as operações em blocos separados, da mais recente para a mais antiga.</summary>
    [ObservableProperty]
    private string _logText = "";

    // O ComboBox pode escrever null enquanto a lista é reconstruída.
    partial void OnSelectedStatusChanged(HistoryFilterOption value) => ApplyFilter();

    partial void OnSelectedKindChanged(HistoryFilterOption value) => ApplyFilter();

    partial void OnSelectedManagerChanged(HistoryFilterOption value) => ApplyFilter();

    public void Load()
    {
        _loading = true;
        _all = _history.Snapshot().Reverse().Select(entry => new HistoryRowViewModel(entry)).ToList();

        var previous = SelectedManager?.Key;
        ManagerOptions.Clear();
        ManagerOptions.Add(new("", Localizer.T("All managers")));
        foreach (var id in _all.Select(row => row.Entry.ProviderId).Distinct().Order(ProviderOrder.Instance))
            ManagerOptions.Add(new(id, ProviderDisplayNames.For(id)));
        SelectedManager = ManagerOptions.FirstOrDefault(option => option.Key == previous) ?? ManagerOptions[0];

        _loading = false;
        ApplyFilter();
        LogText = BuildLog(_all);
        if (_provisioningRunsLoaded)
            LoadProvisioningRuns();
    }

    public bool IsProvisioningRunsLoaded => _provisioningRunsLoaded;

    /// <summary>Carrega as execuções de provisionamento apenas quando a aba Provisionamento é aberta.</summary>
    public void EnsureProvisioningRunsLoaded()
    {
        if (_provisioningRunsLoaded)
            return;

        LoadProvisioningRuns();
    }

    public const int ProvisioningTab = 1;

    [ObservableProperty]
    private int _selectedTab;

    /// <summary>Abre na aba Provisionamento, relendo o log: pode haver execuções desde a última visita.</summary>
    public void ShowProvisioning()
    {
        LoadProvisioningRuns();
        SelectedTab = ProvisioningTab;
    }

    public void LoadProvisioningRuns()
    {
        _provisioningRunsLoaded = true;
        var runs = _readProvisioningRuns();
        ProvisioningRuns.Clear();
        foreach (var run in runs)
        {
            var (status, tone) = run.Cancelled ? (Localizer.T("Cancelled"), StatusBadgeSeverity.Info)
                : !run.Completed ? (Localizer.T("Failed"), StatusBadgeSeverity.Error)
                : run.Failures + run.Warnings > 0 ? (Localizer.T("Completed with warnings"), StatusBadgeSeverity.Warning)
                : (Localizer.T("Done"), StatusBadgeSeverity.Success);
            var target = run;
            ProvisioningRuns.Add(new(
                run,
                run.Profile,
                string.Create(CultureInfo.InvariantCulture, $"{run.StartedAtUtc.ToLocalTime():dd/MM/yyyy HH:mm}"),
                string.Create(CultureInfo.InvariantCulture, $"{(int)run.Duration.TotalMinutes}m {run.Duration.Seconds:00}s"),
                run.DryRun ? $"{status} · {Localizer.T("Simulation")}" : status,
                tone,
                new RelayCommand(() => SelectedProvisioningRun = target)));
        }

        SelectedProvisioningRun = runs.Count > 0 ? runs[0] : null;
        OnPropertyChanged(nameof(IsProvisioningHistoryEmpty));
    }

    private static string ReadableProvisioningLine(string line)
    {
        var space = line.IndexOf(' ', StringComparison.Ordinal);
        return space > 0 && DateTimeOffset.TryParse(line.AsSpan(0, space), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)
            ? $"[{at.ToLocalTime():HH:mm:ss}] {line[(space + 1)..]}"
            : line;
    }

    public void SetFilter(string? query)
    {
        _filter = (query ?? "").Trim();
        ApplyFilter();
    }

    public void Remove(HistoryRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        _history.Remove(row.Entry.Id);
    }

    public void ClearConfirmed() => _history.Clear();

    private void ApplyFilter()
    {
        if (_loading)
            return;

        var status = SelectedStatus?.Key ?? "";
        var kind = SelectedKind?.Key ?? "";
        var manager = SelectedManager?.Key ?? "";

        Entries.Clear();
        foreach (var row in _all)
        {
            if (status.Length > 0 && row.StatusKey != status) continue;
            if (kind.Length > 0 && row.Entry.Action != kind) continue;
            if (manager.Length > 0 && row.Entry.ProviderId != manager) continue;
            if (_filter.Length > 0 && !row.DetailsSummary.Contains(_filter, StringComparison.OrdinalIgnoreCase)) continue;
            Entries.Add(row);
        }

        IsEmpty = Entries.Count == 0;
        var filtered = _filter.Length > 0 || status.Length > 0 || kind.Length > 0 || manager.Length > 0;
        EmptyMessage = filtered
            ? Localizer.T("No operation matches the current filters")
            : Localizer.T("No operation has been performed yet");
    }

    private static string BuildLog(List<HistoryRowViewModel> rows)
    {
        var text = new StringBuilder();
        foreach (var row in rows)
        {
            text.Append('▄', 80).AppendLine()
                .Append(Localizer.T("Operation: ")).Append(row.KindLabel).Append(' ').Append(row.SourceLabel).Append(' ')
                .Append(row.TargetName).Append(" [").Append(row.StatusLabel).Append("] — ").AppendLine(row.TimestampTooltip);
            foreach (var line in row.Entry.Output)
                text.AppendLine(line);
            text.AppendLine();
        }

        return text.ToString();
    }
}
