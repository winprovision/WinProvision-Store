using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Providers;

namespace WinProvision.Extensions.OfflinePackage;

/// <summary>Um instalador do pacote na ordem em que roda. <paramref name="Requires"/> são as dependências dele.</summary>
/// <param name="FromWinGet">Veio do <c>winget download</c>: o SHA-256 foi conferido com o manifesto ao montar o pacote.</param>
public sealed record OfflineStep(string Path, PackageFileInfo File, bool IsDependency, IReadOnlyList<string> Requires, bool FromWinGet = false);

public sealed record OfflineOutcome(PackageFileInfo File, bool IsDependency, OperationResult Result);

/// <summary>Planeja e executa a instalação de um pacote offline aberto: dependências primeiro (BLOCO-465).</summary>
public static class OfflinePackageInstallation
{
    public static async Task<OperationResult<IReadOnlyList<OfflineStep>>> PlanAsync(OfflinePackageReader package,
        Func<string, CancellationToken, Task<OperationResult<PackageFileInfo>>> inspect, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(inspect);
        var dependencies = new List<OfflineStep>();
        var items = new List<OfflineStep>();
        // A mesma dependência, trazida por vários pacotes, instala uma vez só.
        var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in package.Index.Items)
        {
            var requires = new List<string>();
            var fromWinGet = string.Equals(item.ProviderId, "winget", StringComparison.OrdinalIgnoreCase);
            foreach (var relative in item.Dependencies)
            {
                var read = await inspect(package.PathOf(relative), cancellationToken).ConfigureAwait(false);
                if (read.Value is not { } file)
                    return Fail(relative, read);
                if (!known.TryGetValue($"{file.Id}\n{file.Version}", out var path))
                {
                    path = known[$"{file.Id}\n{file.Version}"] = package.PathOf(relative);
                    dependencies.Add(new OfflineStep(path, file, true, [], fromWinGet));
                }

                requires.Add(path);
            }

            var main = await inspect(package.PathOf(item.File), cancellationToken).ConfigureAwait(false);
            if (main.Value is not { } info)
                return Fail(item.File, main);
            items.Add(new OfflineStep(package.PathOf(item.File), info, false, requires, fromWinGet));
        }

        return OperationResults.Ok<IReadOnlyList<OfflineStep>>([.. dependencies, .. items]);

        static OperationResult<IReadOnlyList<OfflineStep>> Fail(string file, OperationResult result) =>
            OperationResults.Fail<IReadOnlyList<OfflineStep>>(result.ErrorCode, $"{file}: {result.Message}");
    }

    /// <summary>
    /// A parte de uma fase (BLOCO-468): o que é por usuário só instala na sessão do usuário (FirstLogon); o resto,
    /// inclusive o que não declara escopo, instala como SYSTEM (SetupComplete).
    /// </summary>
    public static IReadOnlyList<OfflineStep> ForPhase(IReadOnlyList<OfflineStep> steps, bool firstLogon)
    {
        ArgumentNullException.ThrowIfNull(steps);
        return steps.Where(s => s.File.PerUser == firstLogon).ToArray();
    }

    /// <summary>Comando do RunOnce que instala, no primeiro logon, o que o SetupComplete deixou.</summary>
    public static string FirstLogonCommand(string executablePath, string packagePath, bool allowUnsigned) =>
        $"\"{executablePath}\" offline install \"{Path.TrimEndingDirectorySeparator(packagePath)}\" --phase first-logon --yes"
        + (allowUnsigned ? " --allow-unsigned" : "");

    /// <summary>Uma falha não derruba o resto; o pacote cuja dependência falhou não é instalado.</summary>
    public static async Task<IReadOnlyList<OfflineOutcome>> RunAsync(IReadOnlyList<OfflineStep> steps,
        Func<OfflineStep, CancellationToken, Task<OperationResult>> install, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(install);
        var results = new Dictionary<OfflineStep, OperationResult>(ReferenceEqualityComparer.Instance);
        var failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cancelled = false;

        async Task Run(OfflineStep step)
        {
            var result = cancelled
                ? OperationResult.CancelledResult("Não executado: a instalação foi cancelada.")
                : step.Requires.Any(failed.Contains)
                    ? OperationResult.Fail(OperationErrorCode.ProcessNonZeroExit, "Não instalado: uma dependência falhou.")
                    : await install(step, cancellationToken).ConfigureAwait(false);
            cancelled |= result.Status == OperationStatus.Cancelled;
            results[step] = result;
            if (result.IsSuccess)
                failed.Remove(step.Path);
            else
                failed.Add(step.Path);
        }

        var dependencies = steps.Where(s => s.IsDependency).ToArray();
        foreach (var step in dependencies)
            await Run(step).ConfigureAwait(false);
        // O ZIP não guarda a ordem entre as dependências: a que falhou ganha uma segunda chance depois das outras.
        if (!cancelled && dependencies.Any(s => results[s].IsSuccess))
        {
            foreach (var step in dependencies.Where(s => !results[s].IsSuccess))
                await Run(step).ConfigureAwait(false);
        }

        foreach (var step in steps.Where(s => !s.IsDependency))
            await Run(step).ConfigureAwait(false);
        return steps.Select(s => new OfflineOutcome(s.File, s.IsDependency, results[s])).ToArray();
    }
}
