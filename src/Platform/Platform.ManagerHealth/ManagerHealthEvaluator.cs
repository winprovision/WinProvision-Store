// Regras adaptadas de UniGetUI ManagerHealthEvaluator.cs
// Copyright (c) 2025 Martí Climent — MIT License. Origem: https://github.com/Devolutions/UniGetUI
using WinProvision.Contracts.Health;

namespace WinProvision.Platform.ManagerHealth;

/// <summary>Regras puras: do histórico ao diagnóstico.</summary>
public static class ManagerHealthEvaluator
{
    /// <summary>Falhas seguidas a partir das quais o gerenciador pede atenção.</summary>
    public const int AttentionFailureThreshold = 2;

    /// <summary>Falha mais antiga que isto aparece no histórico, mas não pede atenção.</summary>
    public static readonly TimeSpan AttentionWindow = TimeSpan.FromDays(1);

    /// <param name="expectsInstalledPackages">Verdadeiro quando uma lista de instalados vazia indica defeito (WinGet).</param>
    public static ManagerHealthReport Evaluate(
        string providerId,
        ManagerHealthRecord record,
        DateTimeOffset now,
        bool enabled,
        bool? found,
        bool expectsInstalledPackages)
    {
        if (!enabled)
            return new(providerId, ManagerHealthState.Disabled, record);

        if (found == false)
            return new(providerId, ManagerHealthState.NotFound, record);

        var failures = Enum.GetValues<ManagerListingKind>()
            .Where(kind => record[kind].ConsecutiveFailures > 0)
            .ToList();

        if (failures.Count > 0)
        {
            var urgent = failures
                .Where(kind => NeedsAttention(record, kind, now, expectsInstalledPackages))
                .OrderByDescending(kind => record[kind].ConsecutiveFailures)
                .ThenByDescending(kind => record[kind].LastFailure)
                .Select(kind => (ManagerListingKind?)kind)
                .FirstOrDefault();
            var shown = urgent ?? failures.MaxBy(kind => record[kind].LastFailure);
            return new(providerId, ManagerHealthState.Failing, record, shown,
                record[shown].LastFailureReason, record[shown].ConsecutiveFailures, urgent is not null);
        }

        if (expectsInstalledPackages && record.Installed is { LastSuccess: not null, LastPackageCount: 0 })
            return new(providerId, ManagerHealthState.Malfunctioning, record, ManagerListingKind.Installed, NeedsAttention: true);

        var checkedOnce = Enum.GetValues<ManagerListingKind>().Any(kind => record[kind].LastSuccess is not null);
        return new(providerId, checkedOnce ? ManagerHealthState.Healthy : ManagerHealthState.Unknown, record);
    }

    private static bool NeedsAttention(
        ManagerHealthRecord record, ManagerListingKind kind, DateTimeOffset now, bool expectsInstalledPackages)
    {
        var listing = record[kind];
        if (listing.LastFailure is not { } last || last < now - AttentionWindow)
            return false;

        // Timeout isolado costuma ser rede lenta: só conta se nada funcionou desde o começo da sequência.
        if (listing.LastFailureWasTimeout)
        {
            var since = listing.FailureStreakStart ?? last;
            return listing.ConsecutiveFailures >= AttentionFailureThreshold
                && !Enum.GetValues<ManagerListingKind>().Any(other => record[other].LastSuccess > since);
        }

        var threshold = kind == ManagerListingKind.Installed && expectsInstalledPackages ? 1 : AttentionFailureThreshold;
        return listing.ConsecutiveFailures >= threshold;
    }
}
