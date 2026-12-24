namespace WinProvision.Providers.InstallerPackages.Interop;

/// <summary>Fatos de identidade do provedor Installer packages.</summary>
public static class InstallerPackagesIdentity
{
    public const string ProviderId = "installer";
}

/// <summary>Um feed cadastrado pelo usuário. <see cref="AllowUnsigned"/> aceita instaladores que o Windows não reconhece como assinados.</summary>
public sealed record FeedSource(string Name, Uri Location, bool AllowUnsigned);

/// <summary>Um instalador publicado num feed. <see cref="Sha256"/> só é nulo em feeds de pasta.</summary>
public sealed record FeedItem(
    string Id,
    string Name,
    string Version,
    Uri Location,
    string? Sha256,
    long Size,
    IReadOnlyList<string> Architectures,
    InstallerDetails Details);

/// <summary>Um pacote oferecido e o feed que o publica.</summary>
public sealed record FeedOffer(FeedSource Feed, FeedItem Item);

/// <summary>Arquivo do feed que não pode ser oferecido e o motivo.</summary>
public sealed record FeedProblem(string File, string Reason);
