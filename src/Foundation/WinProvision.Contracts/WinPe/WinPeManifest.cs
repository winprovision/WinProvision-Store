namespace WinProvision.Contracts.WinPe;

/// <summary>Registro de integridade de um arquivo incluído na mídia WinPE.</summary>
/// <param name="RelativePath">Caminho relativo à raiz da mídia, com separador <c>/</c>.</param>
/// <param name="SizeBytes">Tamanho do arquivo em bytes.</param>
/// <param name="Sha256">Hash SHA-256 em hexadecimal minúsculo (64 caracteres).</param>
public sealed record WinPeManifestFileEntry(string RelativePath, long SizeBytes, string Sha256);

/// <summary>Manifesto gravado em <c>WinProvision\WinPE\winpe-manifest.json</c>.</summary>
public sealed record WinPeManifest(
    int SchemaVersion,
    Guid MediaId,
    string GeneratedAtUtc,
    string ConfigFile,
    IReadOnlyList<WinPeManifestFileEntry> Files)
{
    public const int CurrentSchemaVersion = 1;
    public const string DefaultFileName = "winpe-manifest.json";
    public const string DefaultConfigFileName = "winpe-config.json";
}
