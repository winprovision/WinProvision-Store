using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Provisioning;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Providers.Provisioning.Profile;

namespace WinProvision.Composition;

/// <summary>
/// "Aplicar neste PC" da página App: monta a pasta que o <c>collection apply</c> lê e o executa elevado, com um só pedido
/// de administrador. Preparo dos gerenciadores, itens por usuário, janela de andamento, resultado e retomada são do comando.
/// </summary>
public sealed class AppCollectionLauncher(
    IElevationService elevation, IProcessRunner processes, string cliExecutable, string workDirectory,
    Func<bool>? isAdministratorAccount = null)
{
    private const int RebootRequiredExitCode = 3010;
    private const int WarningsExitCode = 4;

    /// <summary>Se os ajustes do usuário também vão para as contas criadas depois.</summary>
    public Func<bool>? IncludeNewUsers { get; set; }

    /// <summary>A coleção pode ser <c>.ubundle</c>/<c>.json</c> (online) ou <c>.zip</c> (offline).</summary>
    public async Task<OperationResult> ApplyAsync(
        string? collectionPath, IReadOnlyList<string> officeXmlPaths, string? profilePath, CancellationToken cancellationToken = default)
    {
        if (collectionPath is null && officeXmlPaths.Count == 0 && profilePath is null)
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "nenhum perfil, coleção ou office.xml foi escolhido.");

        // Com a senha de outro administrador no UAC, os programas por usuário iriam para a conta errada.
        if (isAdministratorAccount?.Invoke() == false)
            return OperationResult.Fail(OperationErrorCode.ElevationRequired,
                "esta conta não é administradora; entre com uma conta de administrador para aplicar.");

        var folder = Path.Combine(workDirectory, Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            if (collectionPath is not null)
            {
                var offline = collectionPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
                File.Copy(collectionPath, Path.Combine(folder,
                    offline ? ProvisioningMediaLayout.OfflineCollectionFileName : ProvisioningMediaLayout.OnlineCollectionFileName));
            }

            foreach (var (source, name) in officeXmlPaths.Zip(ProvisioningMediaLayout.OfficeXmlFileNames))
                File.Copy(source, Path.Combine(folder, name));

            if (profilePath is not null)
            {
                var profile = await ProfileFolder.ReadAsync(profilePath, cancellationToken).ConfigureAwait(false);
                if (!profile.IsSuccess || profile.Value is null)
                    return OperationResult.Fail(profile.ErrorCode, profile.Message ?? "perfil inválido.");
                ProfileFolder.Copy(profile.Value, folder);
            }

            var prepared = await elevation.PrepareAsync(cliExecutable,
                    IncludeNewUsers?.Invoke() == true ? ["collection", "apply", folder, "--new-users"] : ["collection", "apply", folder],
                    cancellationToken)
                .ConfigureAwait(false);
            if (!prepared.IsSuccess || prepared.Value is null)
                return OperationResult.Fail(prepared.ErrorCode, prepared.Message ?? "não foi possível pedir privilégios de administrador.");

            var run = await processes.RunAsync(
                new ProcessRunOptions(prepared.Value.FileName, prepared.Value.Arguments), cancellationToken).ConfigureAwait(false);
            return run.ExitCode switch
            {
                0 => OperationResult.Ok(),
                RebootRequiredExitCode => OperationResult.RebootRequired(),
                WarningsExitCode => new(OperationStatus.PartialSuccess, Message: "aplicado com avisos."),
                _ => OperationResult.Fail(OperationErrorCode.Unknown, $"collection apply terminou com o código {run.ExitCode}.", run.ExitCode),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return OperationResult.Fail(OperationErrorCode.Unknown, ex.Message);
        }
        finally
        {
            // A retomada usa uma cópia própria: a pasta de trabalho não precisa ficar.
            TryDelete(folder);
        }
    }

    private static void TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Melhor esforço: uma sobra em %LOCALAPPDATA% não muda o resultado.
        }
    }
}
