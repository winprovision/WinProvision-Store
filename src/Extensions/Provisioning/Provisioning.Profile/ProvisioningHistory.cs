using System.Globalization;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>Uma execução lida do <c>provisioning.log</c>. <c>Completed</c> indica que o log chegou ao fim dela.</summary>
public sealed record ProvisioningRun(
    DateTimeOffset StartedAtUtc, string Profile, bool DryRun, bool Completed, int Failures, TimeSpan Duration, IReadOnlyList<string> Lines, int Warnings = 0,
    bool Cancelled = false);

/// <summary>Reconstrói as execuções (CLI, FirstLogon e GUI gravam no mesmo log), lendo em streaming.</summary>
public static class ProvisioningHistory
{
    internal const string Start = "Início";
    internal const string End = "Fim.";
    internal const string Cancel = "Cancelado pelo usuário.";
    private const string DryRunMark = " (dry-run)";
    private const int MaxLinesPerRun = 500;

    public static IReadOnlyList<ProvisioningRun> Read(IEnumerable<string> paths, int maxRuns = 50)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return [.. paths.SelectMany(path => ReadFile(path, maxRuns)).OrderByDescending(run => run.StartedAtUtc).Take(maxRuns)];
    }

    private static Queue<ProvisioningRun> ReadFile(string path, int maxRuns)
    {
        var runs = new Queue<ProvisioningRun>();
        Builder? current = null;
        try
        {
            if (!File.Exists(path))
                return runs;

            using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            while (reader.ReadLine() is { } line)
            {
                var space = line.IndexOf(' ', StringComparison.Ordinal);
                if (space <= 0 || !DateTimeOffset.TryParse(line.AsSpan(0, space), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at))
                    continue;

                var message = line[(space + 1)..];
                if (message.StartsWith(Start + ":", StringComparison.Ordinal) || message.StartsWith(Start + DryRunMark + ":", StringComparison.Ordinal))
                {
                    Flush();
                    var name = message[(message.IndexOf(':', StringComparison.Ordinal) + 1)..].Trim();
                    current = new Builder(at, name.EndsWith('.') ? name[..^1] : name, message.StartsWith(Start + DryRunMark, StringComparison.Ordinal));
                }

                if (current is null)
                    continue;

                current.Last = at;
                current.Completed |= message == End;
                current.Cancelled |= message == Cancel;
                if (message.Contains(": Failed - ", StringComparison.Ordinal))
                    current.Failures++;
                else if (message.Contains(" (aviso) - ", StringComparison.Ordinal))
                    current.Warnings++;
                if (current.Lines.Count < MaxLinesPerRun)
                    current.Lines.Add(line);
            }

            Flush();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sem acesso a um dos logs, os demais continuam valendo.
        }

        return runs;

        void Flush()
        {
            if (current is null)
                return;
            runs.Enqueue(new(current.At, current.Profile, current.DryRun, current.Completed, current.Failures, current.Last - current.At, current.Lines, current.Warnings, current.Cancelled));
            if (runs.Count > maxRuns)
                runs.Dequeue();
            current = null;
        }
    }

    private sealed class Builder(DateTimeOffset at, string profile, bool dryRun)
    {
        public DateTimeOffset At { get; } = at;
        public string Profile { get; } = profile;
        public bool DryRun { get; } = dryRun;
        public DateTimeOffset Last { get; set; } = at;
        public bool Completed { get; set; }
        public bool Cancelled { get; set; }
        public int Failures { get; set; }
        public int Warnings { get; set; }
        public List<string> Lines { get; } = [];
    }
}
