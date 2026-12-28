using System.Security.AccessControl;
using System.Security.Principal;
using WinProvision.Contracts.Operations;

namespace WinProvision.Extensions.WinPe.Build;

/// <summary>
/// Sessão de trabalho isolada e protegida sob <c>%ProgramData%\WinProvision-WinPeWork\&lt;guid&gt;</c>
/// usada pelo worker elevado durante a geração da mídia WinPE.
/// </summary>
public sealed record WinPeProtectedWorkSession(
    string WorkRootDirectory,
    string RunDirectory,
    string BootWorkDirectory,
    string StagingDirectory,
    string TemplateCacheDirectory);

/// <summary>
/// Cria e valida a raiz de trabalho protegida (<c>%ProgramData%\WinProvision-WinPeWork</c>) com ACL restrita
/// (sem herança; controle total apenas para <c>Administrators</c> e <c>SYSTEM</c>; dono <c>Administrators</c>)
/// e fornece subpastas isoladas por execução (GUID).
/// </summary>
public interface IWinPeProtectedWorkRoot
{
    /// <summary>Raiz protegida (<c>%ProgramData%\WinProvision-WinPeWork</c>).</summary>
    string WorkRootDirectory { get; }

    /// <summary>
    /// Reserva a raiz para uma única geração por vez, entre processos, até o retorno ser descartado.
    /// Falha se outra geração estiver em andamento.
    /// </summary>
    OperationResult<IDisposable> AcquireExclusiveUse();

    /// <summary>
    /// Valida <see cref="WorkRootDirectory"/> (recusando reparse points),
    /// garante dono <c>Administrators</c> e ACL protegida, e cria a subpasta de execução (GUID)
    /// e o cache de template já com a ACL restrita.
    /// </summary>
    OperationResult<WinPeProtectedWorkSession> PrepareRunSession();

    /// <summary>Lista subpastas de execuções anteriores sob <see cref="WorkRootDirectory"/> para limpeza segura.</summary>
    IReadOnlyList<string> EnumeratePreviousRunDirectories(string? excludeRunDirectory = null);
}

/// <summary>Permissões NTFS das pastas protegidas, isoladas para os testes não tocarem no sistema real.</summary>
public interface IWinPeDirectoryProtection
{
    /// <summary>Verdadeiro somente quando o dono é <c>Administrators</c> ou <c>SYSTEM</c>.</summary>
    bool IsOwnedByAdministrators(string path);

    /// <summary>Cria a pasta já protegida (sem herança; só <c>Administrators</c> e <c>SYSTEM</c>).</summary>
    void CreateProtected(string path);
}

/// <summary>Implementação real de <see cref="IWinPeDirectoryProtection"/>; exige processo elevado.</summary>
public sealed class WindowsWinPeDirectoryProtection : IWinPeDirectoryProtection
{
    public bool IsOwnedByAdministrators(string path)
    {
        var owner = new DirectoryInfo(path).GetAccessControl(AccessControlSections.Owner)
            .GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        return owner is not null
            && (owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) || owner.IsWellKnown(WellKnownSidType.LocalSystemSid));
    }

    public void CreateProtected(string path)
    {
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);

        var security = new DirectorySecurity();
        security.SetOwner(admins);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var identity in new[] { admins, system })
        {
            security.AddAccessRule(new FileSystemAccessRule(
                identity,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
        }

        FileSystemAclExtensions.CreateDirectory(security, path);
    }
}

/// <summary>
/// Implementação real em Windows de <see cref="IWinPeProtectedWorkRoot"/> compatível com NativeAOT.
/// A raiz é própria: <c>%ProgramData%\WinProvision</c> guarda logs gravados sem elevação e não é alterada.
/// </summary>
public sealed class WindowsWinPeProtectedWorkRoot : IWinPeProtectedWorkRoot
{
    public const string WorkRootFolderName = "WinProvision-WinPeWork";
    public const string TemplateCacheFolderName = "template-cache";
    public const string LockFileName = ".lock";

    private const int SharingViolationHResult = unchecked((int)0x80070020);

    private readonly IWinPeBuildFileSystem _fileSystem;
    private readonly IWinPeDirectoryProtection _protection;

    public WindowsWinPeProtectedWorkRoot(
        string? programDataDirectory = null,
        IWinPeBuildFileSystem? fileSystem = null,
        IWinPeDirectoryProtection? protection = null)
    {
        var baseProgramData = string.IsNullOrWhiteSpace(programDataDirectory)
            ? Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
            : programDataDirectory;
        if (string.IsNullOrWhiteSpace(baseProgramData) || !Path.IsPathFullyQualified(baseProgramData))
            throw new ArgumentException("Caminho de ProgramData inválido.", nameof(programDataDirectory));

        WorkRootDirectory = NormalizeDir(Path.Combine(baseProgramData, WorkRootFolderName));
        _fileSystem = fileSystem ?? RealWinPeBuildFileSystem.Instance;
        _protection = protection ?? new WindowsWinPeDirectoryProtection();
    }

    public string WorkRootDirectory { get; }

    public OperationResult<IDisposable> AcquireExclusiveUse()
    {
        try
        {
            var root = EnsureProtectedDirectory(WorkRootDirectory);
            if (!root.IsSuccess)
                return OperationResults.Fail<IDisposable>(root.ErrorCode, root.Message!);

            // O Windows solta a trava mesmo se o processo cair; por isso arquivo aberto, e não um marcador.
            return OperationResults.Ok<IDisposable>(new FileStream(
                Path.Combine(WorkRootDirectory, LockFileName),
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None));
        }
        catch (IOException ex) when (ex.HResult == SharingViolationHResult)
        {
            return OperationResults.Fail<IDisposable>(
                OperationErrorCode.Unknown,
                "Outra geração de mídia WinPE está em andamento. Aguarde o término e tente novamente.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or PrivilegeNotHeldException)
        {
            return OperationResults.Fail<IDisposable>(
                OperationErrorCode.ElevationRequired,
                $"Não foi possível preparar a pasta protegida '{WorkRootDirectory}': {ex.Message}");
        }
    }

    public OperationResult<WinPeProtectedWorkSession> PrepareRunSession()
    {
        try
        {
            var templateCacheDir = NormalizeDir(Path.Combine(WorkRootDirectory, TemplateCacheFolderName));
            var runDir = NormalizeDir(Path.Combine(WorkRootDirectory, Guid.NewGuid().ToString("N")));
            var bootWorkDir = NormalizeDir(Path.Combine(runDir, "boot-work"));
            var stagingDir = NormalizeDir(Path.Combine(runDir, "staging"));

            foreach (var path in new[] { WorkRootDirectory, templateCacheDir, runDir, bootWorkDir, stagingDir })
            {
                var result = EnsureProtectedDirectory(path);
                if (!result.IsSuccess)
                    return OperationResults.Fail<WinPeProtectedWorkSession>(result.ErrorCode, result.Message!);
            }

            return OperationResults.Ok(new WinPeProtectedWorkSession(
                WorkRootDirectory: WorkRootDirectory,
                RunDirectory: runDir,
                BootWorkDirectory: bootWorkDir,
                StagingDirectory: stagingDir,
                TemplateCacheDirectory: templateCacheDir));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or PrivilegeNotHeldException)
        {
            return OperationResults.Fail<WinPeProtectedWorkSession>(
                OperationErrorCode.ElevationRequired,
                $"Não foi possível preparar a pasta protegida '{WorkRootDirectory}': {ex.Message}");
        }
    }

    public IReadOnlyList<string> EnumeratePreviousRunDirectories(string? excludeRunDirectory = null)
    {
        if (!_fileSystem.DirectoryExists(WorkRootDirectory) || _fileSystem.IsReparsePoint(WorkRootDirectory))
            return [];

        var excluded = string.IsNullOrWhiteSpace(excludeRunDirectory)
            ? null
            : NormalizeDir(excludeRunDirectory);
        var cacheDir = NormalizeDir(Path.Combine(WorkRootDirectory, TemplateCacheFolderName));

        var result = new List<string>();
        foreach (var dir in _fileSystem.EnumerateDirectories(WorkRootDirectory))
        {
            var normalized = NormalizeDir(dir);
            if (string.Equals(normalized, cacheDir, StringComparison.OrdinalIgnoreCase))
                continue;
            if (excluded is not null && string.Equals(normalized, excluded, StringComparison.OrdinalIgnoreCase))
                continue;

            result.Add(normalized);
        }

        return result;
    }

    private OperationResult EnsureProtectedDirectory(string path)
    {
        if (_fileSystem.IsReparsePoint(path))
        {
            return OperationResult.Fail(
                OperationErrorCode.InvalidArgument,
                $"'{path}' é uma junção ou link simbólico e foi recusada por segurança.");
        }

        if (_fileSystem.FileExists(path))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, $"'{path}' já existe como arquivo.");

        if (_fileSystem.DirectoryExists(path))
        {
            if (_protection.IsOwnedByAdministrators(path))
                return OperationResult.Ok();

            // Criada por um usuário comum: o conteúdo não é confiável (ex.: template adulterado). Apaga sem seguir junções.
            _fileSystem.DeleteDirectory(path, recursive: true);
        }

        _protection.CreateProtected(path);
        return _protection.IsOwnedByAdministrators(path) && !_fileSystem.IsReparsePoint(path)
            ? OperationResult.Ok()
            : OperationResult.Fail(OperationErrorCode.InvalidArgument, $"Não foi possível proteger '{path}'.");
    }

    private static string NormalizeDir(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
}
