using WinProvision.Engine.Base.Versioning;
using WinProvision.Providers.InstallerPackages.Interop;

namespace WinProvision.Providers.InstallerPackages.Inventory;

/// <summary>Um pacote do feed que está instalado neste computador.</summary>
public sealed record InstalledOffer(FeedOffer Offer, ArpEntry Entry, string InstalledVersion)
{
    public bool HasUpdate => VersionComparer.Compare(Offer.Item.Version, InstalledVersion) > 0;
}

/// <summary>Cruza os pacotes oferecidos com os programas registrados no Windows.</summary>
public sealed class InstalledFeedPackages(InstallReceipts receipts, Func<IReadOnlyList<ArpEntry>>? readEntries = null)
{
    private readonly Func<IReadOnlyList<ArpEntry>> _readEntries = readEntries ?? ArpEntries.Read;

    public IReadOnlyList<ArpEntry> ReadEntries() => _readEntries();

    /// <summary>Um resultado por id: publicado em mais de um feed, vale o da versão mais nova.</summary>
    public IReadOnlyList<InstalledOffer> Match(IEnumerable<FeedOffer> offers)
    {
        ArgumentNullException.ThrowIfNull(offers);
        var entries = _readEntries();
        var installed = new List<InstalledOffer>();
        foreach (var sameId in offers.GroupBy(o => o.Item.Id, StringComparer.OrdinalIgnoreCase))
        {
            foreach (var offer in sameId.OrderByDescending(o => o.Item.Version, Comparer<string>.Create(VersionComparer.Compare)))
            {
                if ((InstalledMatcher.Find(offer.Item, entries) ?? Learned(offer.Item, entries)) is not { } entry)
                    continue;
                installed.Add(new InstalledOffer(offer, entry, receipts.InstalledVersion(offer.Item.Id, entry)));
                break;
            }
        }

        return installed;
    }

    /// <summary>
    /// Guarda a versão recém-instalada; falso quando o programa não aparece no registro. Quando nem o manifesto nem o nome o
    /// identificam, aprende a entrada que a instalação criou, se for uma só (BLOCO-462).
    /// </summary>
    /// <param name="before">Programas registrados antes de o instalador rodar.</param>
    public bool RecordInstalled(FeedItem item, IReadOnlyList<ArpEntry> before)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(before);
        var entries = _readEntries();
        if (InstalledMatcher.Find(item, entries) is { } known)
        {
            receipts.Record(item.Id, known, item.Version);
            return true;
        }

        var existed = before.Select(e => (e.PerMachine, e.Key.ToUpperInvariant())).ToHashSet();
        var created = entries.Where(e => !existed.Contains((e.PerMachine, e.Key.ToUpperInvariant()))
            && !e.Hidden && e.DisplayName is not null
            && InstalledMatcher.PublishersAgree(item.Details.Publisher, e.Publisher)).ToArray();
        // Duas ou mais novas: não há como saber qual é, e errar faria desinstalar outro programa.
        if ((created.Length == 1 ? created[0] : Learned(item, entries)) is not { } entry)
            return false;

        receipts.Record(item.Id, entry, item.Version, learned: true);
        return true;
    }

    // A chave aprendida só vale quando o manifesto não diz qual é.
    private ArpEntry? Learned(FeedItem item, IReadOnlyList<ArpEntry> entries) =>
        item.Details.UninstallKey is null && receipts.LearnedKey(item.Id) is { } key
            ? entries.FirstOrDefault(e => string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase)
                && InstalledMatcher.PublishersAgree(item.Details.Publisher, e.Publisher))
            : null;
}
