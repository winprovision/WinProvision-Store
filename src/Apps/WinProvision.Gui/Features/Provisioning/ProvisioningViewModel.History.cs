using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinProvision.Gui.Shared.Controls;
using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Profile;

namespace WinProvision.Gui.Features.Provisioning;

public sealed record RunCard(
    ProvisioningRun Run, string Title, string Detail, string Status, StatusBadgeSeverity Tone, bool IsSelected, IRelayCommand Select)
{
    /// <summary>Data e hora locais da execução (<c>20/12/2026 19:42</c>).</summary>
    public string When => string.Create(CultureInfo.InvariantCulture, $"{Run.StartedAtUtc.ToLocalTime():dd/MM/yyyy HH:mm}");

    /// <summary>Duração curta (<c>6m 18s</c>).</summary>
    public string Duration => string.Create(CultureInfo.InvariantCulture, $"{(int)Run.Duration.TotalMinutes}m {Run.Duration.Seconds:00}s");
}

/// <summary>Aba 5: execuções lidas do <c>provisioning.log</c> pelo backend.</summary>
public sealed partial class ProvisioningViewModel
{
    private IReadOnlyList<ProvisioningRun> _runs = [];

    public ObservableCollection<RunCard> Runs { get; } = [];

    /// <summary>0 todos, 1 concluídos, 2 com alertas.</summary>
    [ObservableProperty] private int _historyFilter;

    [ObservableProperty] private ProvisioningRun? _selectedRun;

    public bool IsHistoryEmpty => Runs.Count == 0;

    public bool HasSelectedRun => SelectedRun is not null;

    public Action? OpenHistory { get; set; }

    public Action? OpenLogs { get; set; }

    /// <summary>As duas execuções mais recentes, uma por linha.</summary>
    public string LatestRunSummary => Runs.Count > 0
        ? string.Join(Environment.NewLine, Runs.Take(2).Select(run => $"{run.When} · {run.Title} · {run.Status}"))
        : Localizer.T("No profile has been applied yet.");

    [RelayCommand]
    private void OpenHistoryPage() => OpenHistory?.Invoke();

    [RelayCommand]
    private void OpenLogsPage() => OpenLogs?.Invoke();

    public string RunLog => SelectedRun is null ? "" : string.Join(Environment.NewLine, SelectedRun.Lines.Select(Readable));

    public bool ShowsAllRuns { get => HistoryFilter == 0; set => Filter(0, value); }

    public bool ShowsCompletedRuns { get => HistoryFilter == 1; set => Filter(1, value); }

    public bool ShowsAlertRuns { get => HistoryFilter == 2; set => Filter(2, value); }

    private void Filter(int index, bool on)
    {
        if (on)
            HistoryFilter = index;
        OnPropertyChanged(nameof(ShowsAllRuns));
        OnPropertyChanged(nameof(ShowsCompletedRuns));
        OnPropertyChanged(nameof(ShowsAlertRuns));
    }

    partial void OnHistoryFilterChanged(int value) => BuildRuns();

    partial void OnSelectedRunChanged(ProvisioningRun? value)
    {
        OnPropertyChanged(nameof(HasSelectedRun));
        OnPropertyChanged(nameof(RunLog));
        BuildRuns();
    }

    partial void ShowHistory()
    {
        _runs = ProvisioningHistory.Read(_log.Paths);
        // Começa na mais recente.
        SelectedRun = _runs.Count > 0 ? _runs[0] : null;
        BuildRuns();
    }

    private void BuildRuns()
    {
        Runs.Clear();
        foreach (var run in _runs.Take(10))
        {
            var clean = run.Completed && run.Failures + run.Warnings == 0;
            if (HistoryFilter == 1 && !clean || HistoryFilter == 2 && clean)
                continue;

            var (status, tone) = run.Cancelled ? (Localizer.T("Cancelled"), StatusBadgeSeverity.Info)
                : !run.Completed ? (Localizer.T("Failed"), StatusBadgeSeverity.Error)
                : run.Failures + run.Warnings > 0 ? (Localizer.T("Completed with warnings"), StatusBadgeSeverity.Warning)
                : (Localizer.T("Done"), StatusBadgeSeverity.Success);
            var detail = string.Create(CultureInfo.InvariantCulture,
                $"{run.StartedAtUtc.ToLocalTime():dd/MM/yyyy HH:mm} • {(int)run.Duration.TotalMinutes}m {run.Duration.Seconds:00}s");
            if (run.DryRun)
                detail += " • " + Localizer.T("Simulation");
            var target = run;
            Runs.Add(new(run, run.Profile, detail, status, tone, run == SelectedRun, new RelayCommand(() => SelectedRun = target)));
        }

        OnPropertyChanged(nameof(IsHistoryEmpty));
        OnPropertyChanged(nameof(LatestRunSummary));
    }

    private static string Readable(string line)
    {
        var space = line.IndexOf(' ', StringComparison.Ordinal);
        return DateTimeOffset.TryParse(line.AsSpan(0, space), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)
            ? $"[{at.ToLocalTime():HH:mm:ss}] {line[(space + 1)..]}"
            : line;
    }

    [RelayCommand]
    private async Task CopyLogAsync()
    {
        if (CopyText is null || SelectedRun is null)
            return;

        await CopyText(RunLog);
        StatusMessage = Localizer.T("Log copied.");
    }

    [RelayCommand]
    private async Task ExportLogsAsync()
    {
        if (PickSave is null || await PickSave("provisioning.log") is not { Length: > 0 } target)
            return;

        if (Try(() => File.WriteAllLines(target, _runs.Reverse().SelectMany(run => run.Lines))))
            StatusMessage = string.Format(Localizer.T("Logs saved to {0}."), target);
    }

    [RelayCommand]
    private async Task RunAgainAsync()
    {
        if (IsBusy || SelectedRun is not { } run)
            return;

        if (Profiles.FirstOrDefault(entry => entry.Name == run.Profile) is not { } profile)
        {
            StatusMessage = string.Format(Localizer.T("The profile {0} is not in the library anymore."), "\"" + run.Profile + "\"");
            return;
        }

        SelectedProfile = profile;
        await ApplyAsync();
    }
}
