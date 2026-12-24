// Adaptado de UniGetUI.PackageEngine.Managers.WinInstaller.Internal.InstallerFile — Copyright (c) 2025 Martí Climent — MIT License.
// Origem: https://github.com/Devolutions/UniGetUI. Ver THIRD-PARTY-NOTICES.md (BLOCO-429).
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace WinProvision.Providers.InstallerPackages.Interop;

public sealed record InstallerDetails(
    InstallerKind Kind,
    string? Publisher = null,
    string? ProductCode = null,
    string? UpgradeCode = null,
    string? UninstallKey = null,
    string? DisplayName = null,
    string? InstallArguments = null,
    string? UninstallArguments = null,
    string? Scope = null)
{
    /// <summary>Argumentos que o instalador exige sempre, com ou sem janela.</summary>
    public string? CustomArguments { get; init; }

    /// <summary>Códigos de saída, além do zero, que também significam sucesso.</summary>
    public IReadOnlyList<int>? SuccessCodes { get; init; }

    /// <summary>Códigos de saída que significam sucesso com reinicialização pendente.</summary>
    public IReadOnlyList<int>? RebootCodes { get; init; }

    public bool PerUser => Scope == UserScope;

    public bool PerMachine => Scope == MachineScope;

    public const string UserScope = "user";
    public const string MachineScope = "machine";

    public FeedIndexWindows ToIndex() => new()
    {
        Installer = InstallerKinds.Name(Kind),
        Publisher = Publisher,
        ProductCode = ProductCode,
        UpgradeCode = UpgradeCode,
        UninstallKey = UninstallKey,
        DisplayName = DisplayName,
        InstallArguments = InstallArguments,
        UninstallArguments = UninstallArguments,
        Scope = Scope,
        CustomArguments = CustomArguments,
        SuccessCodes = SuccessCodes is null ? null : [.. SuccessCodes],
        RebootCodes = RebootCodes is null ? null : [.. RebootCodes],
    };

    public static InstallerDetails? FromIndex(FeedIndexWindows? index) =>
        index is null || InstallerKinds.Parse(index.Installer) is not { } kind
            ? null
            : new InstallerDetails(kind, Clean(index.Publisher), ParseGuid(index.ProductCode), ParseGuid(index.UpgradeCode),
                Clean(index.UninstallKey), Clean(index.DisplayName), Clean(index.InstallArguments), Clean(index.UninstallArguments),
                ParseScope(index.Scope))
            {
                CustomArguments = Clean(index.CustomArguments),
                SuccessCodes = index.SuccessCodes,
                RebootCodes = index.RebootCodes,
            };

    public static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public static string? ParseGuid(string? value) =>
        Guid.TryParse(value, out Guid guid) ? guid.ToString("B").ToUpperInvariant() : null;

    public static string? ParseScope(string? scope) => scope?.Trim().ToLowerInvariant() switch
    {
        UserScope => UserScope,
        MachineScope => MachineScope,
        _ => null,
    };
}

public sealed record InstallerMetadata(
    string Id,
    string Name,
    string Version,
    IReadOnlyList<string> Architectures,
    InstallerDetails Details);

public static partial class InstallerFile
{
    public static readonly string[] Extensions = [".exe", ".msi"];
    private const int MaxManifestBytes = 64 * 1024;

    public static bool IsMsi(string path) => Path.GetExtension(path).Equals(".msi", StringComparison.OrdinalIgnoreCase);

    public static bool IsUninstaller(string path) =>
        Path.GetFileName(path).Contains("uninst", StringComparison.OrdinalIgnoreCase);

    public static string ManifestPath(string file) => Path.ChangeExtension(file, ".json");

    public static InstallerMetadata Read(string file)
    {
        var manifest = ReadManifest(file);
        string stem = Path.GetFileNameWithoutExtension(file);
        return IsMsi(file)
            ? FromMsi(MsiDatabase.Read(file), manifest, stem)
            : FromExe(PeReader.Read(file), manifest, stem);
    }

    public static InstallerManifest? ReadManifest(string file)
    {
        string path = ManifestPath(file);
        if (!File.Exists(path))
            return null;
        if (new FileInfo(path).Length > MaxManifestBytes)
            throw new InvalidDataException($"O manifesto {Path.GetFileName(path)} passa de {MaxManifestBytes} bytes.");
        try
        {
            return JsonSerializer.Deserialize(File.ReadAllBytes(path), InstallerManifestJsonContext.Default.InstallerManifest);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"O manifesto {Path.GetFileName(path)} não é válido: {ex.Message}");
        }
    }

    /// <summary>Grava o manifesto que reproduz, ao lado de uma cópia do instalador, o que o feed informa sobre ele.</summary>
    public static Task WriteManifestAsync(string path, string id, string name, string version, IReadOnlyList<string> architectures,
        InstallerDetails details, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(details);
        var manifest = new InstallerManifest
        {
            Id = id,
            Name = name,
            Version = version,
            Architectures = architectures.Count > 0 ? [.. architectures] : null,
            Installer = InstallerKinds.Name(details.Kind),
            Publisher = details.Publisher,
            UpgradeCode = details.UpgradeCode,
            UninstallKey = details.UninstallKey,
            DisplayName = details.DisplayName,
            InstallArguments = details.InstallArguments,
            UninstallArguments = details.UninstallArguments,
            Scope = details.Scope,
            CustomArguments = details.CustomArguments,
            SuccessCodes = details.SuccessCodes is null ? null : [.. details.SuccessCodes],
            RebootCodes = details.RebootCodes is null ? null : [.. details.RebootCodes],
        };
        return File.WriteAllBytesAsync(path, JsonSerializer.SerializeToUtf8Bytes(manifest, InstallerManifestJsonContext.Default.InstallerManifest), cancellationToken);
    }

    public static InstallerMetadata FromExe(PeInfo pe, InstallerManifest? manifest, string stem)
    {
        var kind = InstallerKinds.Parse(manifest?.Installer) ?? InstallerKinds.Detect(pe);
        if (kind == InstallerKind.Msi)
            throw new InvalidDataException("Um .exe não pode ser instalado como .msi.");
        string name = InstallerDetails.Clean(manifest?.Name)
            ?? CleanName(pe.Text("ProductName")) ?? CleanName(pe.Text("FileDescription"), isProductName: false)
            ?? CleanName(stem, isProductName: false) ?? stem;
        string version = InstallerDetails.Clean(manifest?.Version)
            ?? CleanVersion(pe.Text("ProductVersion")) ?? CleanVersion(pe.FixedProductVersion)
            ?? CleanVersion(pe.Text("FileVersion")) ?? CleanVersion(pe.FixedFileVersion)
            ?? throw new InvalidDataException($"O arquivo não informa a versão. Escreva-a como \"version\" em {stem}.json.");
        // Nulo: o pacote é listado, mas só instala com a janela do próprio instalador (BLOCO-458).
        string? arguments = InstallerDetails.Clean(manifest?.InstallArguments) ?? InstallerKinds.InstallArguments(kind);
        IReadOnlyList<string> architectures = manifest?.Architectures is { } listed ? Architectures(listed)
            : pe.Machine switch
            {
                PeReader.MachineAmd64 => ["x64"],
                PeReader.MachineArm64 => ["arm64"],
                _ => [],
            };
        var details = new InstallerDetails(kind,
            InstallerDetails.Clean(manifest?.Publisher) ?? pe.Text("CompanyName"),
            UpgradeCode: InstallerDetails.ParseGuid(manifest?.UpgradeCode),
            UninstallKey: InstallerDetails.Clean(manifest?.UninstallKey),
            DisplayName: InstallerDetails.Clean(manifest?.DisplayName),
            InstallArguments: arguments,
            UninstallArguments: InstallerDetails.Clean(manifest?.UninstallArguments),
            Scope: InstallerDetails.ParseScope(manifest?.Scope))
        {
            CustomArguments = InstallerDetails.Clean(manifest?.CustomArguments),
            SuccessCodes = manifest?.SuccessCodes,
            RebootCodes = manifest?.RebootCodes,
        };
        return new InstallerMetadata(InstallerDetails.Clean(manifest?.Id) ?? MakeId(name), name, version, architectures, details);
    }

    public static InstallerMetadata FromMsi(MsiInfo msi, InstallerManifest? manifest, string stem)
    {
        string? productCode = InstallerDetails.ParseGuid(msi.Property("ProductCode"))
            ?? throw new InvalidDataException("Não tem ProductCode.");
        if (msi.ExternalMedia is { } external)
            throw new InvalidDataException($"Instala arquivos que não estão dentro dele ({external}). Publique um .msi único, com os gabinetes embutidos.");
        string? upgradeCode = InstallerDetails.ParseGuid(manifest?.UpgradeCode) ?? InstallerDetails.ParseGuid(msi.Property("UpgradeCode"));
        string version = InstallerDetails.Clean(manifest?.Version) ?? msi.Property("ProductVersion")
            ?? throw new InvalidDataException("Não tem ProductVersion.");
        string? productName = msi.Property("ProductName");
        string name = InstallerDetails.Clean(manifest?.Name) ?? CleanName(productName) ?? stem;
        string? scope = InstallerDetails.ParseScope(manifest?.Scope)
            ?? (msi.Property("ALLUSERS") is null || (msi.Property("ALLUSERS") == "2" && msi.Property("MSIINSTALLPERUSER") == "1")
                ? InstallerDetails.UserScope
                : msi.Property("ALLUSERS") == "1" ? InstallerDetails.MachineScope : null);
        var details = new InstallerDetails(InstallerKind.Msi,
            InstallerDetails.Clean(manifest?.Publisher) ?? msi.Property("Manufacturer"),
            productCode,
            upgradeCode,
            InstallerDetails.Clean(manifest?.UninstallKey),
            InstallerDetails.Clean(manifest?.DisplayName) ?? productName,
            InstallerDetails.Clean(manifest?.InstallArguments) ?? InstallerKinds.InstallArguments(InstallerKind.Msi),
            InstallerDetails.Clean(manifest?.UninstallArguments),
            scope)
        {
            CustomArguments = InstallerDetails.Clean(manifest?.CustomArguments),
            SuccessCodes = manifest?.SuccessCodes,
            RebootCodes = manifest?.RebootCodes,
        };
        string id = InstallerDetails.Clean(manifest?.Id) ?? upgradeCode ?? productCode;
        IReadOnlyList<string> architectures = manifest?.Architectures is { } listed ? Architectures(listed)
            : TemplateArchitectures(msi.Template);
        return new InstallerMetadata(id, name, version, architectures, details);
    }

    public static IReadOnlyList<string> TemplateArchitectures(string? template)
    {
        string platform = (template ?? "").Split(';')[0].Trim();
        return platform.ToLowerInvariant() switch
        {
            "x64" or "amd64" => ["x64"],
            "arm64" => ["arm64"],
            "intel" or "" => ["x86"],
            _ => [platform.ToLowerInvariant()],
        };
    }

    public static IReadOnlyList<string> Architectures(IEnumerable<string?> listed) =>
        listed.OfType<string>().Select(a => a.Trim().ToLowerInvariant() switch
        {
            "amd64" or "x86_64" => "x64",
            "aarch64" => "arm64",
            "i386" or "i686" => "x86",
            var other => other,
        }).Where(a => a.Length > 0).Distinct().ToArray();

    public static int ArchitectureFit(IReadOnlyList<string> architectures, Architecture machine)
    {
        if (architectures.Count == 0)
            return 1;
        int best = 0;
        foreach (string architecture in architectures)
        {
            int fit = architecture switch
            {
                "x86" => machine == Architecture.X86 ? 3 : machine is Architecture.X64 or Architecture.Arm64 ? 1 : 0,
                "x64" => machine == Architecture.X64 ? 3 : machine == Architecture.Arm64 ? 2 : 0,
                "arm64" => machine == Architecture.Arm64 ? 3 : 0,
                _ => 0,
            };
            best = Math.Max(best, fit);
        }
        return best;
    }

    [GeneratedRegex(@"^\s*v?(\d+(?:\s*[.,]\s*\d+)*)", RegexOptions.IgnoreCase)]
    private static partial Regex LeadingVersion();

    public static string? CleanVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || LeadingVersion().Match(text) is not { Success: true } match)
            return null;
        string version = string.Concat(match.Groups[1].Value.Where(c => !char.IsWhiteSpace(c))).Replace(',', '.');
        return version.Split('.').All(part => part.TrimStart('0').Length == 0) ? null : version;
    }

    [GeneratedRegex(@"(\s*\([^()]*\b(?:x64|x86|arm64|64-bit|32-bit|bit|edition)\b[^()]*\)|[\s._-]+(?:(?:version\s+\d+(?:\.\d+)*|v?\d+(?:\.\d+)+)[a-z]?|x64|x86|arm64|win(?:32|64)?|64-bit|32-bit))\s*$",
        RegexOptions.IgnoreCase)]
    private static partial Regex TrailingVersionOrArchitecture();

    [GeneratedRegex(@"[\s._-]+(?:setup|installer|install)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingSetupWord();

    public static string? CleanName(string? text, bool isProductName = true)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        string name = text.Trim();
        for (string previous = ""; previous != name;)
        {
            previous = name;
            string shorter = TrailingVersionOrArchitecture().Replace(name, "").Trim();
            if (!isProductName)
                shorter = TrailingSetupWord().Replace(shorter, "").Trim();
            if (shorter.Length > 0)
                name = shorter;
        }
        return name.Length > 0 ? name : null;
    }

    [GeneratedRegex(@"[^\p{L}\p{M}\p{N}+_-]+")]
    private static partial Regex IdSeparators();

    public static string MakeId(string name)
    {
        string id = IdSeparators().Replace(name.Normalize(System.Text.NormalizationForm.FormC), ".").Trim('.', '-');
        return id.Length > 0 ? id : "package";
    }
}

public sealed class InstallerManifest
{
    [JsonPropertyName("id")]
    public string? Id { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("version")]
    public string? Version { get; init; }

    [JsonPropertyName("architectures")]
    public string?[]? Architectures { get; init; }

    [JsonPropertyName("installer")]
    public string? Installer { get; init; }

    [JsonPropertyName("publisher")]
    public string? Publisher { get; init; }

    [JsonPropertyName("upgradeCode")]
    public string? UpgradeCode { get; init; }

    [JsonPropertyName("uninstallKey")]
    public string? UninstallKey { get; init; }

    [JsonPropertyName("displayName")]
    public string? DisplayName { get; init; }

    [JsonPropertyName("installArguments")]
    public string? InstallArguments { get; init; }

    [JsonPropertyName("uninstallArguments")]
    public string? UninstallArguments { get; init; }

    [JsonPropertyName("scope")]
    public string? Scope { get; init; }

    [JsonPropertyName("customArguments")]
    public string? CustomArguments { get; init; }

    [JsonPropertyName("successCodes")]
    public int[]? SuccessCodes { get; init; }

    [JsonPropertyName("rebootCodes")]
    public int[]? RebootCodes { get; init; }
}

[JsonSourceGenerationOptions(ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(InstallerManifest))]
public partial class InstallerManifestJsonContext : JsonSerializerContext;
