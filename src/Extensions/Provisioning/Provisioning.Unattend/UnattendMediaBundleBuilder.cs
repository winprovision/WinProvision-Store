using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using WinProvision.Contracts.Provisioning;

namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Asset auxiliar (wallpaper, XML do Office, etc.) a copiar para dentro de <c>WinProvision\App\</c>.</summary>
public sealed record UnattendBundleAsset(string SourcePath, string RelativeDestinationPath);

/// <summary>Opções para geração de uma pasta/pendrive zero-touch pronto para formatação.</summary>
public sealed record UnattendMediaBundleOptions
{
    public required UnattendPlan Plan { get; init; }

    public required string TargetDirectory { get; init; }

    public byte[]? ProfileJsonBytes { get; init; }

    public IReadOnlyList<UnattendBundleAsset> ProfileAssets { get; init; } = [];

    public string? MsiPath { get; init; }

    public IReadOnlyList<string> LocalDriverFolders { get; init; } = [];

    public DateTimeOffset? Timestamp { get; init; }
}

/// <summary>Registro de integridade de um arquivo do pacote zero-touch.</summary>
public sealed record UnattendBundleFileEntry(string RelativePath, long SizeBytes, string Sha256);

/// <summary>Manifesto gravado em <c>WinProvision\bundle-manifest.json</c>.</summary>
public sealed record UnattendBundleManifest(
    int SchemaVersion,
    string GeneratedAtUtc,
    string AnswerFile,
    IReadOnlyList<UnattendBundleFileEntry> Files);

/// <summary>Resultado da exportação da mídia zero-touch.</summary>
public sealed record UnattendMediaBundleResult(
    string TargetDirectory,
    IReadOnlyList<UnattendBundleFileEntry> Files,
    IReadOnlyList<UnattendIssue> Warnings);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(UnattendBundleManifest))]
internal sealed partial class UnattendBundleJsonContext : JsonSerializerContext;

/// <summary>
/// Monta uma pasta/pendrive zero-touch completo (<c>autounattend.xml</c>, <c>pe.cmd</c> opcional,
/// <c>WinProvision\App\winprovision-profile.json</c>, assets, MSI, <c>$WinPEDriver$\</c> e manifesto SHA-256).
/// </summary>
public static class UnattendMediaBundleBuilder
{
    public const string WinProvisionFolder = ProvisioningMediaLayout.RootFolder;
    public const string AppFolder = ProvisioningMediaLayout.AppRelativeFolder;
    public const string DriversFolder = "$WinPEDriver$";
    public const string ProfileFileName = "winprovision-profile.json";
    public const string ManifestFileName = "bundle-manifest.json";
    /// <summary>A mídia não leva o WinProvision: sem ele, o primeiro logon não aplica o perfil.</summary>
    public const string MissingInstallerCode = "bundle.missingMsi";

    private const string FallbackMsiFileName = "WinProvision.Store-installer.msi";

    public static UnattendMediaBundleResult Export(UnattendMediaBundleOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.Plan);

        if (string.IsNullOrWhiteSpace(options.TargetDirectory))
            throw new UnattendException("The target directory is required.");

        var targetRoot = Path.GetFullPath(options.TargetDirectory);
        var hasProfile = options.ProfileJsonBytes is { Length: > 0 };
        var plan = hasProfile
            ? UnattendFirstLogonBuilder.WithProfile(options.Plan)
            : options.Plan;

        var validation = UnattendValidator.Validate(plan);
        if (!validation.IsValid)
            throw new UnattendException(string.Join(Environment.NewLine, validation.Errors.Select(e => e.Message)));

        var warnings = validation.Warnings.ToList();
        var written = new List<UnattendBundleFileEntry>();

        Directory.CreateDirectory(targetRoot);

        // Valida todos os caminhos de assets, MSI e drivers antes de gravar qualquer coisa.
        var winProvRoot = Path.GetFullPath(Path.Combine(targetRoot, WinProvisionFolder));
        var appRoot = Path.GetFullPath(Path.Combine(targetRoot, AppFolder));
        var validatedAssets = ValidateAssets(appRoot, options.ProfileAssets);
        var msiDestination = ValidateMsi(appRoot, options.MsiPath);
        var validatedDrivers = ValidateDrivers(options.LocalDriverFolders);

        void RecordFile(string fullPath)
        {
            var info = new FileInfo(fullPath);
            var relative = Path.GetRelativePath(targetRoot, fullPath).Replace('\\', '/');
            var sha256 = ComputeSha256(fullPath);
            written.Add(new UnattendBundleFileEntry(relative, info.Length, sha256));
        }

        void WriteBytes(string fullPath, byte[] bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            File.WriteAllBytes(fullPath, bytes);
            RecordFile(fullPath);
        }

        void CopyFile(string source, string destination)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            if (!string.Equals(Path.GetFullPath(source), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase))
                File.Copy(source, destination, overwrite: true);
            RecordFile(destination);
        }

        var usesExternalPeScript = plan.DiskAndPe.PeMode is UnattendPeMode.GeneratedScript or UnattendPeMode.CustomScript;
        var xmlBytes = usesExternalPeScript
            ? UnattendXmlBuilder.BuildBytes(plan, new UnattendWinPeBuildOptions(UnattendIsoWriter.ExternalPeScriptFileName))
            : UnattendXmlBuilder.BuildBytes(plan);
        WriteBytes(Path.Combine(targetRoot, plan.OutputOptions.FileName), xmlBytes);

        if (usesExternalPeScript)
            WriteBytes(Path.Combine(targetRoot, UnattendIsoWriter.ExternalPeScriptFileName), UnattendWinPeScriptBuilder.BuildScriptBytes(plan));

        if (hasProfile)
            WriteBytes(Path.Combine(appRoot, ProfileFileName), options.ProfileJsonBytes!);

        foreach (var (source, destination) in validatedAssets)
            CopyFile(source, destination);

        if (msiDestination is not null)
            CopyFile(options.MsiPath!, msiDestination);
        else if (hasProfile && (!Directory.Exists(appRoot)
            || (!Directory.EnumerateFiles(appRoot, "WinProvision.Store-*.msi").Any()
                && !File.Exists(Path.Combine(appRoot, "winprovision.exe")))))
            warnings.Add(new UnattendIssue(MissingInstallerCode, $@"Copy WinProvision.Store-*.msi into the {AppFolder} folder to enable offline auto-install at FirstLogon."));

        var driversRoot = Path.GetFullPath(Path.Combine(targetRoot, DriversFolder));
        foreach (var driverFolder in validatedDrivers)
        {
            var folderName = Path.GetFileName(driverFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var destinationBase = Path.Combine(driversRoot, folderName);
            foreach (var file in Directory.EnumerateFiles(driverFolder, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(driverFolder, file);
                CopyFile(file, Path.Combine(destinationBase, rel));
            }
        }

        var generatedAt = (options.Timestamp ?? DateTimeOffset.UtcNow).UtcDateTime.ToString("O");
        var manifest = new UnattendBundleManifest(
            SchemaVersion: 1,
            GeneratedAtUtc: generatedAt,
            AnswerFile: plan.OutputOptions.FileName,
            Files: written);
        var manifestBytes = new UTF8Encoding(false).GetBytes(JsonSerializer.Serialize(manifest, UnattendBundleJsonContext.Default.UnattendBundleManifest));
        var manifestPath = Path.Combine(winProvRoot, ManifestFileName);
        Directory.CreateDirectory(winProvRoot);
        File.WriteAllBytes(manifestPath, manifestBytes);
        RecordFile(manifestPath);

        return new UnattendMediaBundleResult(targetRoot, written, warnings);
    }

    /// <summary>
    /// Confere uma mídia exportada: arquivos e hashes SHA-256 do manifesto e a presença do <c>pe.cmd</c>
    /// quando o arquivo de resposta o chama. Não grava nada.
    /// </summary>
    public static UnattendValidationResult ValidateDirectory(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var root = Path.GetFullPath(directory);
        var manifestPath = Path.Combine(root, WinProvisionFolder, ManifestFileName);
        if (!File.Exists(manifestPath))
            return Failure("bundle.manifest", $"'{ManifestFileName}' was not found.");

        UnattendBundleManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize(File.ReadAllBytes(manifestPath), UnattendBundleJsonContext.Default.UnattendBundleManifest);
        }
        catch (JsonException)
        {
            manifest = null;
        }

        if (manifest is not { Files: not null, AnswerFile: not null })
            return Failure("bundle.manifest", $"'{ManifestFileName}' is not a valid manifest.");

        var errors = new List<UnattendIssue>();
        var prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        string? Resolve(string relative)
        {
            var full = Path.GetFullPath(Path.Combine(root, relative));
            return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? full : null;
        }

        foreach (var entry in manifest.Files)
        {
            if (Resolve(entry.RelativePath) is not { } path)
                errors.Add(new("bundle.path", $"The manifest points outside the media: '{entry.RelativePath}'."));
            else if (!File.Exists(path))
                errors.Add(new("bundle.missingFile", $"Missing file: '{entry.RelativePath}'."));
            else if (!string.Equals(ComputeSha256(path), entry.Sha256, StringComparison.OrdinalIgnoreCase))
                errors.Add(new("bundle.hash", $"The file was changed after export: '{entry.RelativePath}'."));
        }

        var answerFile = Resolve(manifest.AnswerFile);
        if (answerFile is null || !File.Exists(answerFile))
            errors.Add(new("bundle.answerFile", $"Missing answer file: '{manifest.AnswerFile}'."));
        else if (File.ReadAllText(answerFile).Contains($@"%d:\{UnattendIsoWriter.ExternalPeScriptFileName}", StringComparison.OrdinalIgnoreCase)
            && !File.Exists(Path.Combine(root, UnattendIsoWriter.ExternalPeScriptFileName)))
        {
            errors.Add(new("bundle.peScript", $"The answer file calls '{UnattendIsoWriter.ExternalPeScriptFileName}', which is missing."));
        }

        return new(errors, []);

        static UnattendValidationResult Failure(string code, string message) => new([new(code, message)], []);
    }

    private static List<(string Source, string Destination)> ValidateAssets(string winProvRoot, IReadOnlyList<UnattendBundleAsset> assets)
    {
        var prefix = winProvRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var resolved = new List<(string, string)>(assets.Count);
        foreach (var asset in assets)
        {
            if (string.IsNullOrWhiteSpace(asset.RelativeDestinationPath)
                || asset.RelativeDestinationPath.Any(char.IsControl)
                || Path.IsPathRooted(asset.RelativeDestinationPath))
            {
                throw new UnattendException($"Unsafe bundle asset destination path: '{asset.RelativeDestinationPath}'.");
            }

            var destination = Path.GetFullPath(Path.Combine(winProvRoot, asset.RelativeDestinationPath));
            if (!destination.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new UnattendException($"Bundle asset escapes the {AppFolder} folder: '{asset.RelativeDestinationPath}'.");

            if (!File.Exists(asset.SourcePath))
                throw new UnattendException($"Bundle asset not found: '{asset.SourcePath}'.");

            resolved.Add((asset.SourcePath, destination));
        }

        return resolved;
    }

    private static string? ValidateMsi(string winProvRoot, string? msiPath)
    {
        if (string.IsNullOrWhiteSpace(msiPath))
            return null;

        if (!File.Exists(msiPath))
            throw new UnattendException($"MSI file not found: '{msiPath}'.");

        var name = Path.GetFileName(msiPath);
        var targetName = name.StartsWith("WinProvision.Store-", StringComparison.OrdinalIgnoreCase)
                         && name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)
            ? name
            : FallbackMsiFileName;
        return Path.Combine(winProvRoot, targetName);
    }

    private static List<string> ValidateDrivers(IReadOnlyList<string> driverFolders)
    {
        var list = new List<string>(driverFolders.Count);
        foreach (var folder in driverFolders)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                throw new UnattendException($"Driver folder not found: '{folder}'.");
            list.Add(Path.GetFullPath(folder));
        }

        return list;
    }

    private static string ComputeSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
