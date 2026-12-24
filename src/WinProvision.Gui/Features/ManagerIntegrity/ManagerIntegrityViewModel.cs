// Porte adaptado de UniGetUI.Avalonia/ViewModels/Pages/ManagerHealthViewModel.cs
// Copyright (c) 2025 Martí Climent — MIT License. Origem: https://github.com/Devolutions/UniGetUI
using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using WinProvision.Contracts.Health;
using WinProvision.Gui.Features.Managers;
using WinProvision.Gui.Shared;
using WinProvision.Gui.Shared.Controls;
using WinProvision.Orchestration;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Features.ManagerIntegrity;

/// <summary>Cartão de um gerenciador na página de integridade, já com os textos prontos.</summary>
public sealed record ManagerIntegrityItem(
    ManagerHealthRow Manager,
    string State,
    StatusBadgeSeverity Severity,
    string Description,
    IReadOnlyList<string> Listings,
    bool NeedsAttention,
    bool CanRepair);

/// <summary>Integridade dos gerenciadores: junta o estado atual de cada motor ao histórico das listagens.</summary>
public sealed class ManagerIntegrityViewModel
{
    private readonly IManagerHealthService _health;
    private readonly ManagersViewModel _managers;
    private readonly MultiProviderOrchestrator _packages;

    public ManagerIntegrityViewModel(IManagerHealthService health, ManagersViewModel managers, MultiProviderOrchestrator packages)
    {
        _health = health;
        _managers = managers;
        _packages = packages;
        _health.Changed += _ => Changed?.Invoke();
        CheckAgainCommand = new AsyncRelayCommand(CheckAgainAsync);
    }

    /// <summary>Pode vir de qualquer thread.</summary>
    public event Action? Changed;

    public IAsyncRelayCommand CheckAgainCommand { get; }

    /// <summary>Gerenciadores que pedem atenção primeiro, desativados por último.</summary>
    public IReadOnlyList<ManagerIntegrityItem> Items() =>
        _managers.Managers
            .Select(Describe)
            .OrderByDescending(item => item.NeedsAttention)
            .ThenBy(item => !item.Manager.IsEnabled)
            .ToList();

    public string Summary(IReadOnlyList<ManagerIntegrityItem> items)
    {
        var attention = items.Count(item => item.NeedsAttention);
        return attention == 0
            ? Localizer.T("No package manager needs attention.")
            : string.Format(Localizer.T("{0} package manager(s) need attention."), attention);
    }

    private async Task CheckAgainAsync()
    {
        await _managers.RefreshAsync();
        await _packages.GetInstalledAsync();
        await _packages.GetUpgradesAsync(includeUnknown: true);
        Changed?.Invoke();
    }

    private ManagerIntegrityItem Describe(ManagerHealthRow row)
    {
        bool? found = row.IsChecked ? row.IsHealthy || row.Info.ExecutablePath is not null : null;
        var report = _health.Evaluate(row.ProviderId, row.IsEnabled, found);

        var (state, severity, description) = report.State switch
        {
            ManagerHealthState.Healthy => (Localizer.T("Healthy"), StatusBadgeSeverity.Success,
                Localizer.T("Its last listings completed normally.")),
            ManagerHealthState.Failing => (Localizer.T("Failing"),
                report.NeedsAttention ? StatusBadgeSeverity.Error : StatusBadgeSeverity.Warning,
                string.Format(Localizer.T("{0} failed {1} time(s) in a row: {2}"),
                    ListingName(report.FailingListing), report.ConsecutiveFailures, report.Reason)),
            ManagerHealthState.Malfunctioning => (Localizer.T("Malfunctioning"), StatusBadgeSeverity.Error,
                string.Format(Localizer.T("{0} listed no installed packages, which usually means it is not working properly."), row.DisplayName)),
            ManagerHealthState.NotFound => (Localizer.T("Not found"), StatusBadgeSeverity.Warning,
                string.Format(Localizer.T("{0} is enabled but could not be found on this computer."), row.DisplayName)),
            ManagerHealthState.Disabled => (Localizer.T("Disabled"), StatusBadgeSeverity.Info,
                string.Format(Localizer.T("{0} is disabled"), row.DisplayName)),
            _ => (Localizer.T("Not checked yet"), StatusBadgeSeverity.Info,
                Localizer.T("No listing has run since this record started.")),
        };

        var listings = Enum.GetValues<ManagerListingKind>()
            .Select(kind => ListingLine(kind, report.Record[kind]))
            .ToList();

        return new ManagerIntegrityItem(row, state, severity, description, listings, report.NeedsAttention,
            report.State is ManagerHealthState.Failing or ManagerHealthState.Malfunctioning or ManagerHealthState.NotFound);
    }

    private static string ListingName(ManagerListingKind? kind) => kind switch
    {
        ManagerListingKind.Search => Localizer.T("Search"),
        ManagerListingKind.Installed => Localizer.T("Installed packages"),
        _ => Localizer.T("Updates"),
    };

    public static string ListingLine(ManagerListingKind kind, ManagerListingHealth listing)
    {
        var line = $"{ListingName(kind)} — " + (listing.LastSuccess is { } success
            ? string.Format(Localizer.T("Last success: {0}"), Date(success))
            : Localizer.T("Last success: never"));
        if (listing.RecentDurationsMs.Count > 0)
            line += " · " + string.Format(Localizer.T("Average duration: {0} s"), (listing.RecentDurationsMs.Average() / 1000d).ToString("0.0", Culture));
        if (listing.LastFailure is { } failure)
            line += Environment.NewLine + string.Format(Localizer.T("Last failure: {0}"), Date(failure)) + $" ({listing.LastFailureReason})";
        return line;
    }

    /// <summary>Datas e números seguem o idioma da interface, não o formato regional do Windows.</summary>
    private static CultureInfo Culture => InterfaceCulture.For(Localizer.Current.Locale);

    private static string Date(DateTimeOffset value) => value.ToLocalTime().ToString("g", Culture);
}
