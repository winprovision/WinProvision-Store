using System.Text.Json;
using System.Text.Json.Serialization;
using WinProvision.Contracts.Operations;
using WinProvision.Providers.InstallerPackages.Interop;

namespace WinProvision.Providers.InstallerPackages.Catalog;

/// <summary>Feeds cadastrados pelo usuário, num JSON em <c>%LOCALAPPDATA%\WinProvision</c>. A interface e a CLI usam o mesmo arquivo.</summary>
public sealed class FeedSourceStore(string path)
{
    private const int MaxNameLength = 64;
    private readonly Lock _gate = new();

    /// <summary>Lê os feeds. Lança <see cref="InvalidDataException"/> com o arquivo corrompido, para nada ser gravado por cima dele.</summary>
    public IReadOnlyList<FeedSource> Load()
    {
        lock (_gate)
            return ReadFile();
    }

    public OperationResult Add(string name, string url) => Change(feeds =>
    {
        name = name.Trim();
        if (name.Length is 0 or > MaxNameLength || !char.IsLetterOrDigit(name[0])
            || !name.All(c => char.IsLetterOrDigit(c) || c is ' ' or '.' or '_' or '-'))
            return (null, $"Nome de fonte inválido: use até {MaxNameLength} letras, números, espaços, pontos, hifens ou sublinhados.");
        if (feeds.Any(f => SameName(f, name)))
            return (null, $"Já existe uma fonte chamada '{name}'.");
        if (!FeedLocation.TryParse(url, out var location))
            return (null, $"'{url}' não é uma URL https nem o caminho completo de uma pasta.");
        return ([.. feeds, new FeedSource(name, location, false)], $"Fonte '{name}' adicionada.");
    });

    public OperationResult Remove(string name) => Change(feeds => feeds.Any(f => SameName(f, name))
        ? (feeds.Where(f => !SameName(f, name)).ToList(), $"Fonte '{name}' removida.")
        : (null, $"Não há fonte chamada '{name}'."));

    public OperationResult SetAllowUnsigned(string name, bool allow) => Change(feeds => feeds.Any(f => SameName(f, name))
        ? (feeds.Select(f => SameName(f, name) ? f with { AllowUnsigned = allow } : f).ToList(),
            allow ? $"A fonte '{name}' passa a aceitar instaladores sem assinatura." : $"A fonte '{name}' passa a exigir assinatura válida.")
        : (null, $"Não há fonte chamada '{name}'."));

    private static bool SameName(FeedSource feed, string name) => string.Equals(feed.Name, name.Trim(), StringComparison.OrdinalIgnoreCase);

    private OperationResult Change(Func<IReadOnlyList<FeedSource>, (IReadOnlyList<FeedSource>? Feeds, string Message)> change)
    {
        lock (_gate)
        {
            try
            {
                var (feeds, message) = change(ReadFile());
                if (feeds is null)
                    return OperationResult.Fail(OperationErrorCode.InvalidArgument, message);

                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var temporary = path + ".tmp";
                File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(
                    feeds.Select(f => new StoredFeed { Name = f.Name, Location = f.Location.IsFile ? f.Location.LocalPath : f.Location.AbsoluteUri, AllowUnsigned = f.AllowUnsigned }).ToArray(),
                    StoredFeedJsonContext.Default.StoredFeedArray));
                File.Move(temporary, path, overwrite: true);
                return OperationResult.Ok(message);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                return OperationResult.Fail(OperationErrorCode.CatalogError, $"Não foi possível gravar as fontes: {ex.Message}");
            }
        }
    }

    private List<FeedSource> ReadFile()
    {
        if (!File.Exists(path))
            return [];
        try
        {
            var stored = JsonSerializer.Deserialize(File.ReadAllBytes(path), StoredFeedJsonContext.Default.StoredFeedArray) ?? [];
            return stored.Select(f => FeedLocation.TryParse(f.Location, out var location)
                ? new FeedSource(f.Name, location, f.AllowUnsigned)
                : throw new InvalidDataException($"a fonte '{f.Name}' em {path} tem um endereço inválido.")).ToList();
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{path} não é um JSON válido ({ex.Message}).");
        }
    }
}

internal sealed class StoredFeed
{
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    [JsonPropertyName("location")]
    public required string Location { get; init; }

    [JsonPropertyName("allowUnsigned")]
    public bool AllowUnsigned { get; init; }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(StoredFeed[]))]
internal sealed partial class StoredFeedJsonContext : JsonSerializerContext;
