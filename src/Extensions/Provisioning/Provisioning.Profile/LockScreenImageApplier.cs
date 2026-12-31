using Microsoft.Win32;
using WinProvision.Contracts.Operations;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Core.Storage;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>
/// Imagem da tela de bloqueio pela política <c>LockScreenImage</c> (ControlPanelDisplay.admx, "Force a specific default
/// lock screen and logon image"), que só vale no Windows Enterprise, Education e Server.
/// </summary>
public sealed class LockScreenImageApplier(
    IRegistryService registry, IProcessRunner processes, IElevationService elevation, string? targetDirectory = null)
{
    public const string PolicyKey = @"SOFTWARE\Policies\Microsoft\Windows\Personalization";
    public const string PolicyValue = "LockScreenImage";

    private static readonly string[] SupportedEditions = ["Enterprise", "Education", "IoTEnterprise", "Server"];

    // A política vale para a máquina toda: a imagem não pode ficar na pasta de um usuário.
    private readonly string _root = targetDirectory ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "WinProvision", "LockScreen");

    public async Task<OperationResult> ApplyAsync(WallpaperItem item, IProfileAssets assets, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(assets);
        var edition = registry.GetString(RegistryHive.LocalMachine, WindowsChangesApplier.EditionKey, "EditionID") ?? "desconhecida";
        if (!SupportedEditions.Any(name => edition.StartsWith(name, StringComparison.OrdinalIgnoreCase)))
            return new(OperationStatus.PartialSuccess,
                Message: $"não aplicada: a política da imagem só vale no Windows Enterprise, Education e Server (edição atual: {edition}).");

        var source = await ImageFiles.ReadAsync(item, assets, cancellationToken).ConfigureAwait(false);
        if (!source.IsSuccess)
            return OperationResult.Fail(source.ErrorCode, source.Message!);

        var (path, hash, name) = source.Value;
        var target = Path.Combine(_root, $"{hash[..12]}_{name}");
        if (File.Exists(target) && registry.GetString(RegistryHive.LocalMachine, PolicyKey, PolicyValue) == target)
            return OperationResult.Ok();

        // O processo elevado não enxerga unidades mapeadas do usuário: a cópia para o disco local é feita antes.
        var staged = Path.Combine(Path.GetTempPath(), $"wp-lock-{Guid.NewGuid():N}{Path.GetExtension(name)}");
        try
        {
            File.Copy(path, staged);
            var quoted = PowerShellText.Quote(target);
            return await PowerShellScripts.RunAsync(processes, elevation,
            [
                $"New-Item -ItemType Directory -Path {PowerShellText.Quote(_root)} -Force | Out-Null\n"
                // O temporário é gravável pelo usuário: o processo elevado lê uma vez, confere o hash e grava o que conferiu.
                + $"$bytes = [System.IO.File]::ReadAllBytes({PowerShellText.Quote(staged)})\n"
                + "$actual = [System.BitConverter]::ToString([System.Security.Cryptography.SHA256]::Create().ComputeHash($bytes)).Replace('-', '')\n"
                + $"if ($actual -ne {PowerShellText.Quote(hash)}) {{ throw 'A imagem mudou antes da cópia.' }}\n"
                + $"[System.IO.File]::WriteAllBytes({quoted}, $bytes)\n"
                + $@"[Microsoft.Win32.Registry]::SetValue('HKEY_LOCAL_MACHINE\{PolicyKey}', '{PolicyValue}', {quoted}, 'String')",
            ], cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return OperationResult.Fail(OperationErrorCode.Unknown, $"não foi possível copiar a imagem: {ex.Message}");
        }
        finally
        {
            DeleteStaged(staged);
        }
    }

    // A cópia herda o atributo somente leitura; uma sobra em %TEMP% não muda o resultado da etapa.
    private static void DeleteStaged(string staged)
    {
        try
        {
            if (!File.Exists(staged))
                return;
            File.SetAttributes(staged, FileAttributes.Normal);
            File.Delete(staged);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
