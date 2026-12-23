using Microsoft.Management.Deployment;

namespace WinProvision.Providers.WinGet.Interop.Com;

/// <summary>Operações comuns de catálogo sobre a API COM.</summary>
public static class WinGetComSession
{
    /// <summary>
    /// Cópia por índice: enumerar as listas da projeção WinRT falha com <see cref="InvalidCastException"/> em NativeAOT.
    /// </summary>
    public static List<T> Copy<T>(IReadOnlyList<T> source)
    {
        var copy = new List<T>(source.Count);
        for (var i = 0; i < source.Count; i++)
            copy.Add(source[i]);
        return copy;
    }

    /// <summary>
    /// Conecta um catálogo composto. <paramref name="sourceName"/> nulo usa todas as fontes configuradas.
    /// Falha de conexão lança <see cref="InvalidOperationException"/>.
    /// </summary>
    public static async Task<(PackageManager Manager, PackageCatalog Catalog)> ConnectAsync(
        IWinGetComFactory factory, string? sourceName, CompositeSearchBehavior behavior, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(factory);
        var manager = factory.CreatePackageManager();
        var options = factory.CreateCompositeOptions();
        var references = sourceName is null
            ? Copy(manager.GetPackageCatalogs())
            : [manager.GetPackageCatalogByName(sourceName) ?? throw new InvalidOperationException($"Fonte '{sourceName}' não encontrada.")];
        foreach (var reference in references)
        {
            reference.AcceptSourceAgreements = true;
            options.Catalogs.Add(reference);
        }

        options.CompositeSearchBehavior = behavior;
        var connection = await manager.CreateCompositePackageCatalog(options).ConnectAsync()
            .AsTask(cancellationToken).ConfigureAwait(false);
        return connection.Status == ConnectResultStatus.Ok
            ? (manager, connection.PackageCatalog)
            : throw new InvalidOperationException($"A API COM do WinGet não conectou ao catálogo ({connection.Status}).");
    }
}
