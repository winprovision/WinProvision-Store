using WinProvision.Contracts.Operations;
using WinProvision.Core.Security;

namespace WinProvision.Providers.Provisioning.Office;

/// <summary>De onde veio o <c>setup.exe</c> do ODT já presente na máquina.</summary>
public enum OdtOrigin
{
    /// <summary>Pacote WinGet <c>Microsoft.OfficeDeploymentTool</c> (extraído em Program Files).</summary>
    WinGet,

    /// <summary><c>Tools/odt/setup.exe</c> ao lado do aplicativo.</summary>
    Tools,

    /// <summary>Instalador oficial de <c>download.microsoft.com</c>, extraído em <c>%LOCALAPPDATA%</c>.</summary>
    OfficialDownload,
}

/// <summary>Um <c>setup.exe</c> do ODT com assinatura Microsoft válida.</summary>
public sealed record OdtInstallation(string SetupPath, OdtOrigin Origin);

/// <summary>Localiza um ODT instalado e, quando preciso, o instala pelo host de pacotes ou pela Microsoft.</summary>
public interface IOdtProvisioner
{
    /// <summary>O ODT disponível agora, ou <c>null</c>. Somente leitura.</summary>
    OdtInstallation? Locate();

    /// <summary>Devolve o ODT já presente, instala o pacote WinGet oficial ou, se falhar, baixa da Microsoft.</summary>
    Task<OperationResult<OdtInstallation>> ProvisionAsync(
        IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default);
}

/// <summary>
/// O <c>setup.exe</c> roda elevado, então só é aceito com assinatura Authenticode da Microsoft, venha de onde vier.
/// A instalação é delegada ao host (<paramref name="install"/>): este módulo não conhece o provedor WinGet.
/// </summary>
public sealed class OdtProvisioner : IOdtProvisioner
{
    public const string PackageId = "Microsoft.OfficeDeploymentTool";

    private readonly Func<IProgress<OperationProgress>?, CancellationToken, Task<OperationResult>>? _install;
    private readonly IReadOnlyList<(string Path, OdtOrigin Origin)> _candidates;
    private readonly Func<string, bool> _isTrusted;
    private readonly IOdtOfficialDownload? _official;

    public OdtProvisioner(
        Func<IProgress<OperationProgress>?, CancellationToken, Task<OperationResult>>? install = null,
        string? toolsRoot = null,
        IReadOnlyList<(string Path, OdtOrigin Origin)>? candidates = null,
        Func<string, bool>? isTrusted = null,
        IOdtOfficialDownload? official = null)
    {
        _official = official;
        _install = install;
        _candidates = candidates ?? DefaultCandidates(toolsRoot);
        _isTrusted = isTrusted ?? (path => AuthenticodeVerifier.IsSignedBy(path, "Microsoft Corporation"));
    }

    public OdtInstallation? Locate()
    {
        foreach (var (path, origin) in _candidates)
        {
            if (File.Exists(path) && _isTrusted(path))
                return new OdtInstallation(path, origin);
        }

        return null;
    }

    public async Task<OperationResult<OdtInstallation>> ProvisionAsync(
        IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (Locate() is { } present)
            return OperationResults.Ok(present);

        const string pinned = "Informe --odt-url <https> e --odt-sha256 <hash>.";
        if (_install is null && _official is null)
            return Fail(OperationErrorCode.ProviderUnavailable, $"Office Deployment Tool não encontrado. {pinned}");

        var code = OperationErrorCode.ProviderUnavailable;
        var reason = "Office Deployment Tool não encontrado.";
        if (_install is not null)
        {
            progress?.Report(new OperationProgress("odt-install", Message: "Instalando o Office Deployment Tool pelo WinGet."));
            var installed = await _install(progress, cancellationToken).ConfigureAwait(false);

            // O WinGet pode devolver erro para um pacote que já extraiu; o que vale é o setup.exe verificado.
            if (Locate() is { } found)
                return OperationResults.Ok(found);

            code = installed.IsSuccess ? OperationErrorCode.ProviderUnavailable : installed.ErrorCode;
            reason = installed.IsSuccess
                ? $"O pacote {PackageId} foi instalado, mas o setup.exe assinado pela Microsoft não foi encontrado."
                : $"Não foi possível instalar o {PackageId}: {installed.Message}";
            if (code == OperationErrorCode.Cancelled)
                return Fail(code, reason);
        }

        if (_official is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var downloaded = await _official.DownloadAsync(progress, cancellationToken).ConfigureAwait(false);
            if (downloaded.Value is { } setup && _isTrusted(setup))
                return OperationResults.Ok(new OdtInstallation(setup, OdtOrigin.OfficialDownload));

            code = downloaded.IsSuccess ? OperationErrorCode.HashMismatch : downloaded.ErrorCode;
            reason = $"{reason} Download oficial da Microsoft: {downloaded.Message ?? "setup.exe recusado."}";
        }

        return Fail(code, $"{reason} {pinned}");
    }

    public static List<(string, OdtOrigin)> DefaultCandidates(string? toolsRoot)
    {
        var candidates = new List<(string, OdtOrigin)>();
        foreach (var variable in new[] { "ProgramW6432", "ProgramFiles", "ProgramFiles(x86)" })
        {
            if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } root)
                candidates.Add((Path.Combine(root, "OfficeDeploymentTool", "setup.exe"), OdtOrigin.WinGet));
        }

        candidates.Add((Path.Combine(OdtOfficialDownload.DefaultDirectory, "setup.exe"), OdtOrigin.OfficialDownload));
        if (toolsRoot is not null)
            candidates.Add((Path.Combine(toolsRoot, "odt", "setup.exe"), OdtOrigin.Tools));
        return [.. candidates.Distinct()];
    }

    private static OperationResult<OdtInstallation> Fail(OperationErrorCode code, string message) =>
        OperationResults.Fail<OdtInstallation>(code, message);
}
