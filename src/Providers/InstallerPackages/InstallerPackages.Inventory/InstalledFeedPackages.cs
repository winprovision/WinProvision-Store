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
                if (InstalledMatcher.Find(offer.Item, entries) is not { } entry)
                    continue;
                installed.Add(new InstalledOffer(offer, entry, receipts.InstalledVersion(offer.Item.Id, entry)));
                break;
            }
        }

        return installed;
    }

    /// <summary>Guarda a versão recém-instalada; falso quando o programa não aparece no registro.</summary>
    public bool RecordInstalled(FeedItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (InstalledMatcher.Find(item, _readEntries()) is not { } entry)
            return false;
        receipts.Record(item.Id, entry, item.Version);
        return true;
    }
}
