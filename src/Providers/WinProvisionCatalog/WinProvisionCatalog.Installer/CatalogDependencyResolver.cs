using WinProvision.Engine.Base.Versioning;

namespace WinProvision.Providers.WinProvisionCatalog.Installer;

/// <summary>Motivo de falha na resolução topológica de dependências.</summary>
public enum CatalogDependencyResolutionFailure
{
    None = 0,
    InvalidInput = 1,
    CycleDetected = 2,
    UnresolvedDependency = 3
}

/// <summary>Resultado determinístico da resolução de dependências do catálogo v3.</summary>
public sealed record CatalogDependencyResolutionResult
{
    public bool IsSuccess => Failure == CatalogDependencyResolutionFailure.None;
    public CatalogDependencyResolutionFailure Failure { get; init; }
    public IReadOnlyList<CatalogDependencyNode> OrderedNodes { get; init; } = [];
    public IReadOnlyList<string> CyclePath { get; init; } = [];
    public string? MissingPackageId { get; init; }
    public string? Reason { get; init; }

    public static CatalogDependencyResolutionResult Success(IReadOnlyList<CatalogDependencyNode> orderedNodes) =>
        new()
        {
            Failure = CatalogDependencyResolutionFailure.None,
            OrderedNodes = orderedNodes
        };

    public static CatalogDependencyResolutionResult Cycle(IReadOnlyList<string> cyclePath) =>
        new()
        {
            Failure = CatalogDependencyResolutionFailure.CycleDetected,
            CyclePath = cyclePath,
            Reason = $"Ciclo de dependências detectado: {string.Join(" -> ", cyclePath)}."
        };

    public static CatalogDependencyResolutionResult Fail(
        CatalogDependencyResolutionFailure failure,
        string reason,
        string? missingPackageId = null) =>
        new()
        {
            Failure = failure,
            MissingPackageId = missingPackageId,
            Reason = reason
        };
}

/// <summary>
/// Resolvedor topológico de dependências do catálogo v3.
/// Devolve dependências antes dos dependentes e detecta ciclos antes de iniciar qualquer instalação.
/// </summary>
public static class CatalogDependencyResolver
{
    private enum VisitState
    {
        Unvisited = 0,
        Visiting = 1,
        Visited = 2
    }

    public static CatalogDependencyResolutionResult Resolve(
        IReadOnlyList<string> rootPackageIds,
        Func<string, CatalogDependencyNode?> resolveNode)
    {
        ArgumentNullException.ThrowIfNull(rootPackageIds);
        ArgumentNullException.ThrowIfNull(resolveNode);

        var roots = rootPackageIds
            .Select(id => new CatalogDependencyCandidate(id))
            .ToArray();

        return Resolve(roots, resolveNode);
    }

    public static CatalogDependencyResolutionResult Resolve(
        IReadOnlyList<CatalogDependencyCandidate> roots,
        Func<string, CatalogDependencyNode?> resolveNode)
    {
        ArgumentNullException.ThrowIfNull(roots);
        ArgumentNullException.ThrowIfNull(resolveNode);

        return ResolveAsync(
            roots,
            (id, _) => Task.FromResult(resolveNode(id)),
            CancellationToken.None).GetAwaiter().GetResult();
    }

    public static Task<CatalogDependencyResolutionResult> ResolveAsync(
        IReadOnlyList<string> rootPackageIds,
        Func<string, CancellationToken, Task<CatalogDependencyNode?>> resolveNodeAsync,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rootPackageIds);
        ArgumentNullException.ThrowIfNull(resolveNodeAsync);

        var roots = rootPackageIds
            .Select(id => new CatalogDependencyCandidate(id))
            .ToArray();

        return ResolveAsync(roots, resolveNodeAsync, cancellationToken);
    }

    public static async Task<CatalogDependencyResolutionResult> ResolveAsync(
        IReadOnlyList<CatalogDependencyCandidate> roots,
        Func<string, CancellationToken, Task<CatalogDependencyNode?>> resolveNodeAsync,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(roots);
        ArgumentNullException.ThrowIfNull(resolveNodeAsync);

        var states = new Dictionary<string, VisitState>(StringComparer.OrdinalIgnoreCase);
        var minVersions = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var resolvedNodes = new Dictionary<string, CatalogDependencyNode>(StringComparer.OrdinalIgnoreCase);
        var stack = new List<string>();
        var orderedIds = new List<string>();

        foreach (var root in roots)
        {
            if (root is null || string.IsNullOrWhiteSpace(root.Id))
            {
                return CatalogDependencyResolutionResult.Fail(
                    CatalogDependencyResolutionFailure.InvalidInput,
                    "Identificador de pacote inválido na lista de raízes.");
            }

            RecordMinVersion(minVersions, root.Id.Trim(), root.MinVersion);

            var failure = await VisitAsync(
                root.Id.Trim(),
                resolveNodeAsync,
                states,
                minVersions,
                resolvedNodes,
                stack,
                orderedIds,
                cancellationToken).ConfigureAwait(false);

            if (failure is not null)
                return failure;
        }

        var ordered = new List<CatalogDependencyNode>(orderedIds.Count);
        foreach (var id in orderedIds)
        {
            var node = resolvedNodes[id];
            minVersions.TryGetValue(id, out var requiredMinVersion);
            ordered.Add(node with { MinVersion = requiredMinVersion });
        }

        return CatalogDependencyResolutionResult.Success(ordered);
    }

    private static async Task<CatalogDependencyResolutionResult?> VisitAsync(
        string packageId,
        Func<string, CancellationToken, Task<CatalogDependencyNode?>> resolveNodeAsync,
        Dictionary<string, VisitState> states,
        Dictionary<string, string?> minVersions,
        Dictionary<string, CatalogDependencyNode> resolvedNodes,
        List<string> stack,
        List<string> orderedIds,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (states.TryGetValue(packageId, out var state))
        {
            if (state == VisitState.Visited)
                return null;

            if (state == VisitState.Visiting)
                return CatalogDependencyResolutionResult.Cycle(BuildCyclePath(stack, packageId));
        }

        states[packageId] = VisitState.Visiting;
        stack.Add(packageId);

        var node = await resolveNodeAsync(packageId, cancellationToken).ConfigureAwait(false);
        if (node is null || string.IsNullOrWhiteSpace(node.Id))
        {
            return CatalogDependencyResolutionResult.Fail(
                CatalogDependencyResolutionFailure.UnresolvedDependency,
                $"Dependência não encontrada no catálogo: '{packageId}'.",
                packageId);
        }

        var canonicalId = node.Id.Trim();
        RecordMinVersion(minVersions, canonicalId, node.MinVersion);
        resolvedNodes[canonicalId] = node;

        if (node.Dependencies is { Count: > 0 })
        {
            foreach (var dep in node.Dependencies)
            {
                if (dep is null || string.IsNullOrWhiteSpace(dep.Id))
                {
                    return CatalogDependencyResolutionResult.Fail(
                        CatalogDependencyResolutionFailure.InvalidInput,
                        $"Dependência com identificador vazio declarada em '{canonicalId}'.");
                }

                var depId = dep.Id.Trim();
                RecordMinVersion(minVersions, depId, dep.MinVersion);

                var depFailure = await VisitAsync(
                    depId,
                    resolveNodeAsync,
                    states,
                    minVersions,
                    resolvedNodes,
                    stack,
                    orderedIds,
                    cancellationToken).ConfigureAwait(false);

                if (depFailure is not null)
                    return depFailure;
            }
        }

        stack.RemoveAt(stack.Count - 1);
        states[packageId] = VisitState.Visited;
        states[canonicalId] = VisitState.Visited;
        orderedIds.Add(canonicalId);

        return null;
    }

    private static void RecordMinVersion(Dictionary<string, string?> minVersions, string id, string? candidateMinVersion)
    {
        if (string.IsNullOrWhiteSpace(candidateMinVersion))
        {
            minVersions.TryAdd(id, null);
            return;
        }

        var trimmed = candidateMinVersion.Trim();
        if (!minVersions.TryGetValue(id, out var existing) || string.IsNullOrWhiteSpace(existing))
        {
            minVersions[id] = trimmed;
            return;
        }

        if (VersionComparer.Compare(trimmed, existing) > 0)
            minVersions[id] = trimmed;
    }

    private static List<string> BuildCyclePath(List<string> stack, string repeatedId)
    {
        var startIndex = stack.FindIndex(item => string.Equals(item, repeatedId, StringComparison.OrdinalIgnoreCase));
        if (startIndex < 0)
            return [.. stack, repeatedId];

        var cycle = new List<string>(stack.Count - startIndex + 1);
        for (var i = startIndex; i < stack.Count; i++)
            cycle.Add(stack[i]);
        cycle.Add(repeatedId);
        return cycle;
    }
}
