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
    /// Executa <paramref name="call"/> mantendo <paramref name="owner"/> vivo até o fim. A projeção do pacote ComInterop
    /// não chama <see cref="GC.KeepAlive"/>: sem outra referência, o coletor libera o objeto no meio da chamada nativa,
    /// e o motor carregado neste processo derruba o app com violação de acesso.
    /// </summary>
    public static async Task<TResult> HoldAsync<TOwner, TResult>(TOwner owner, Func<TOwner, Task<TResult>> call)
        where TOwner : class
    {
        ArgumentNullException.ThrowIfNull(call);
        try
        {
            return await call(owner).ConfigureAwait(false);
        }
        finally
        {
            GC.KeepAlive(owner);
        }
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
        var connection = await HoldAsync(manager.CreateCompositePackageCatalog(options),
            composite => composite.ConnectAsync().AsTask(cancellationToken)).ConfigureAwait(false);
        return connection.Status == ConnectResultStatus.Ok
            ? (manager, connection.PackageCatalog)
            : throw new InvalidOperationException($"A API COM do WinGet não conectou ao catálogo ({connection.Status}).");
    }
}
