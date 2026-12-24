// Modelo adaptado de UniGetUI.PackageEngine.Interfaces/ManagerHealth.cs
// Copyright (c) 2025 Martí Climent — MIT License. Origem: https://github.com/Devolutions/UniGetUI
namespace WinProvision.Contracts.Health;

/// <summary>Tipo de listagem observada em um gerenciador.</summary>
public enum ManagerListingKind
{
    Search,
    Installed,
    Updates,
}

/// <summary>Diagnóstico de um gerenciador, do ponto de vista do que as listagens reais mostraram.</summary>
public enum ManagerHealthState
{
    /// <summary>Nenhuma listagem registrada ainda.</summary>
    Unknown,
    Healthy,
    /// <summary>Ao menos um tipo de listagem falhou e ainda não voltou a funcionar.</summary>
    Failing,
    /// <summary>Responde sem erro, mas não lista nenhum pacote instalado onde deveria haver.</summary>
    Malfunctioning,
    NotFound,
    Disabled,
}

/// <summary>Histórico de um tipo de listagem de um gerenciador.</summary>
public sealed record ManagerListingHealth
{
    public DateTimeOffset? LastSuccess { get; init; }

    public DateTimeOffset? LastFailure { get; init; }

    public string? LastFailureReason { get; init; }

    public bool LastFailureWasTimeout { get; init; }

    public int ConsecutiveFailures { get; init; }

    public DateTimeOffset? FailureStreakStart { get; init; }

    public int? LastPackageCount { get; init; }

    public IReadOnlyList<long> RecentDurationsMs { get; init; } = [];
}

/// <summary>Histórico das três listagens de um gerenciador.</summary>
public sealed record ManagerHealthRecord
{
    public ManagerListingHealth Search { get; init; } = new();

    public ManagerListingHealth Installed { get; init; } = new();

    public ManagerListingHealth Updates { get; init; } = new();

    public ManagerListingHealth this[ManagerListingKind kind] => kind switch
    {
        ManagerListingKind.Search => Search,
        ManagerListingKind.Installed => Installed,
        _ => Updates,
    };
}

/// <summary>Resultado da avaliação de um gerenciador. O texto exibido fica a cargo de quem apresenta.</summary>
public sealed record ManagerHealthReport(
    string ProviderId,
    ManagerHealthState State,
    ManagerHealthRecord Record,
    ManagerListingKind? FailingListing = null,
    string? Reason = null,
    int ConsecutiveFailures = 0,
    bool NeedsAttention = false);

/// <summary>Recebe o desfecho de cada listagem; é o único ponto que o orquestrador conhece.</summary>
public interface IManagerHealthRecorder
{
    /// <param name="failureReason">Nulo quando a listagem funcionou.</param>
    void RecordListing(
        string providerId,
        ManagerListingKind kind,
        TimeSpan duration,
        int packageCount,
        string? failureReason,
        bool timedOut);
}

/// <summary>Histórico persistido e avaliação da integridade dos gerenciadores.</summary>
public interface IManagerHealthService : IManagerHealthRecorder
{
    /// <param name="found">Se o executável foi localizado; nulo quando ninguém verificou.</param>
    ManagerHealthReport Evaluate(string providerId, bool enabled = true, bool? found = null);

    /// <summary>Disparado depois de cada registro, em qualquer thread, com o identificador do provedor.</summary>
    event Action<string>? Changed;
}
