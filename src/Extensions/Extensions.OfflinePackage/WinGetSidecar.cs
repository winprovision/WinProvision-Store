using System.Text.Json;
using System.Text.Json.Serialization;
using WinProvision.Contracts.Operations;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace WinProvision.Extensions.OfflinePackage;

/// <summary>
/// Converte o manifesto que o <c>winget download</c> grava no <c>.json</c> que o Installer packages lê ao lado do instalador
/// (formato em docs/desenvolvimento/pacotes/installer-packages.md), para o pacote offline (BLOCO-463).
/// </summary>
public static class WinGetSidecar
{
    private const int MaxManifestChars = 1024 * 1024;

    // Tipo do WinGet → tipo do Installer packages. O que falta aqui não entra no pacote offline.
    private static readonly Dictionary<string, string> Kinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["msi"] = "msi", ["wix"] = "burn", ["burn"] = "burn", ["inno"] = "inno", ["nullsoft"] = "nsis", ["exe"] = "exe",
    };

    /// <param name="installerFileName">Nome do arquivo baixado: decide entre MSI e EXE.</param>
    /// <param name="installerSha256">SHA-256 calculado do arquivo; escolhe o instalador no manifesto e o confere.</param>
    public static OperationResult<string> Convert(string manifest, string installerFileName, string installerSha256)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentException.ThrowIfNullOrWhiteSpace(installerFileName);
        ArgumentException.ThrowIfNullOrWhiteSpace(installerSha256);

        YamlMappingNode? root = null;
        if (manifest.Length <= MaxManifestChars)
        {
            try
            {
                var yaml = new YamlStream();
                yaml.Load(new StringReader(manifest));
                root = yaml.Documents.Count > 0 ? yaml.Documents[0].RootNode as YamlMappingNode : null;
            }
            catch (YamlException)
            {
                root = null;
            }
        }

        if (root is null || Text(root, "PackageIdentifier") is not { } id || Text(root, "PackageVersion") is not { } version)
            return Fail(OperationErrorCode.CatalogError, "O manifesto do WinGet não pôde ser lido.");

        var installer = Items(root, "Installers").OfType<YamlMappingNode>()
            .FirstOrDefault(i => string.Equals(Text(i, "InstallerSha256"), installerSha256, StringComparison.OrdinalIgnoreCase));
        if (installer is null)
            return Fail(OperationErrorCode.HashMismatch, $"O arquivo baixado de '{id}' não confere com o SHA-256 do manifesto.");

        // O que o instalador não declara vale o da raiz.
        YamlNode? Field(string key) => Child(installer, key) ?? Child(root, key);
        string? Value(string key) => Scalar(Field(key));
        string? Switch(string key) => Text(Child(installer, "InstallerSwitches") as YamlMappingNode, key)
            ?? Text(Child(root, "InstallerSwitches") as YamlMappingNode, key);

        var type = Value("InstallerType") ?? "";
        if (!Kinds.TryGetValue(type, out var kind))
            return Fail(OperationErrorCode.NotSupported, $"'{id}' usa um instalador do tipo '{type}', que o pacote offline não instala.");

        var msi = installerFileName.EndsWith(".msi", StringComparison.OrdinalIgnoreCase);
        if (!msi && !installerFileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return Fail(OperationErrorCode.NotSupported, $"'{id}' não é um .exe nem um .msi.");

        var silent = Switch("Silent") ?? Switch("SilentWithProgress");
        if (!msi && kind == "exe" && silent is null)
            return Fail(OperationErrorCode.NotSupported, $"'{id}' não declara como instalar em silêncio.");

        var entry = (Field("AppsAndFeaturesEntries") as YamlSequenceNode)?.Children.OfType<YamlMappingNode>().FirstOrDefault();
        var elevation = Value("ElevationRequirement");
        var reboot = new List<int>();
        var success = Items(Field("InstallerSuccessCodes")).Select(Number).OfType<int>().ToList();
        foreach (var expected in Items(Field("ExpectedReturnCodes")).OfType<YamlMappingNode>())
        {
            if (Number(Child(expected, "InstallerReturnCode")) is not { } code)
                continue;
            var response = Text(expected, "ReturnResponse");
            if (response is "rebootRequiredToFinish" or "rebootRequiredForInstall" or "rebootInitiated")
                reboot.Add(code);
            else if (response is "alreadyInstalled")
                success.Add(code);
        }

        var architecture = Value("Architecture");
        var document = new SidecarDocument
        {
            Id = id,
            Name = Text(root, "PackageName") ?? Text(entry, "DisplayName") ?? id,
            Version = version,
            Installer = msi ? "msi" : kind == "msi" ? "exe" : kind,
            Publisher = Text(entry, "Publisher") ?? Text(root, "Publisher"),
            InstallArguments = silent,
            CustomArguments = Switch("Custom"),
            UninstallKey = Value("ProductCode") ?? Text(entry, "ProductCode"),
            DisplayName = Text(entry, "DisplayName") ?? Text(root, "PackageName"),
            Architectures = architecture is null or "neutral" ? null : [architecture],
            Scope = Value("Scope") ?? elevation switch { "elevationRequired" => "machine", "elevationProhibited" => "user", _ => null },
            SuccessCodes = success.Count > 0 ? [.. success.Distinct()] : null,
            RebootCodes = reboot.Count > 0 ? [.. reboot.Distinct()] : null,
        };
        return OperationResults.Ok(JsonSerializer.Serialize(document, SidecarJsonContext.Default.SidecarDocument));
    }

    private static OperationResult<string> Fail(OperationErrorCode code, string message) => OperationResults.Fail<string>(code, message);

    private static YamlNode? Child(YamlMappingNode? node, string key) =>
        node is not null && node.Children.TryGetValue(new YamlScalarNode(key), out var value) ? value : null;

    private static string? Scalar(YamlNode? node) =>
        node is YamlScalarNode { Value: { } value } && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    private static string? Text(YamlMappingNode? node, string key) => Scalar(Child(node, key));

    private static IEnumerable<YamlNode> Items(YamlMappingNode node, string key) => Items(Child(node, key));

    private static IEnumerable<YamlNode> Items(YamlNode? node) => node is YamlSequenceNode sequence ? sequence.Children : [];

    // Códigos negativos aparecem como números de 32 bits sem sinal em alguns manifestos.
    private static int? Number(YamlNode? node) =>
        long.TryParse(Scalar(node), System.Globalization.CultureInfo.InvariantCulture, out var value) && value is >= int.MinValue and <= uint.MaxValue
            ? unchecked((int)value)
            : null;
}

internal sealed class SidecarDocument
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Version { get; init; }
    public required string Installer { get; init; }
    public string? Publisher { get; init; }
    public string? InstallArguments { get; init; }
    public string? CustomArguments { get; init; }
    public string? UninstallKey { get; init; }
    public string? DisplayName { get; init; }
    public string[]? Architectures { get; init; }
    public string? Scope { get; init; }
    public int[]? SuccessCodes { get; init; }
    public int[]? RebootCodes { get; init; }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(SidecarDocument))]
internal sealed partial class SidecarJsonContext : JsonSerializerContext;
