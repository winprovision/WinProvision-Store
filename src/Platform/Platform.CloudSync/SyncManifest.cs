using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinProvision.Platform.CloudSync;

public sealed record SyncFileEntry(string Sha256, long Size, DateTimeOffset UpdatedAtUtc);

/// <summary><c>manifest.json</c> do repositório <c>winprovision-data</c>: caminho relativo → conteúdo.</summary>
public sealed record SyncManifest(int SchemaVersion, DateTimeOffset UpdatedAtUtc, Dictionary<string, SyncFileEntry> Files)
{
    public const int CurrentSchemaVersion = 1;

    public static SyncManifest Empty => new(CurrentSchemaVersion, default, new(StringComparer.Ordinal));

    public byte[] ToUtf8() => JsonSerializer.SerializeToUtf8Bytes(this, SyncJsonContext.Default.SyncManifest);

    /// <summary><c>null</c> se o JSON, a versão ou qualquer caminho/hash for inválido.</summary>
    public static SyncManifest? Parse(ReadOnlySpan<byte> utf8)
    {
        try
        {
            var read = JsonSerializer.Deserialize(utf8, SyncJsonContext.Default.SyncManifest);
            if (read is not { SchemaVersion: CurrentSchemaVersion, Files: not null }
                || !read.Files.All(f => SyncPaths.IsValid(f.Key) && f.Value is { Sha256.Length: 64 }))
                return null;
            return read with { Files = new(read.Files, StringComparer.Ordinal) };
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(SyncManifest))]
internal sealed partial class SyncJsonContext : JsonSerializerContext
{
}
