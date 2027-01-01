using System.Net;
using Microsoft.Win32;
using WinProvision.Contracts.Operations;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Core.Storage;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>
/// Explorador, energia, DNS, caminhos longos e política do PowerShell. Só o que o perfil define é alterado.
/// DNS e caminhos longos pedem administrador, sempre pelo serviço de elevação.
/// </summary>
public sealed class SystemSettingsApplier(IRegistryService registry, IProcessRunner processes, IElevationService elevation)
{
    public const string AdvancedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    public const string FileSystemKey = @"SYSTEM\CurrentControlSet\Control\FileSystem";

    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

    private static string System32(string relative) => Path.Combine(Environment.SystemDirectory, relative);

    private static string PowerShellPath => System32(@"WindowsPowerShell\v1.0\powershell.exe");

    public OperationResult ApplyExplorer(ExplorerSection explorer)
    {
        ArgumentNullException.ThrowIfNull(explorer);
        return RegistryWrites.Guard("Explorador", () =>
        {
            foreach (var (name, value) in ExplorerValues(explorer))
                registry.SetDWord(RegistryWrites.Hive, AdvancedKey, name, value);
            return OperationResult.Ok();
        });
    }

    /// <summary>Valores de <see cref="AdvancedKey"/> do usuário que o Explorador define.</summary>
    internal static IReadOnlyList<(string Name, int Value)> ExplorerValues(ExplorerSection explorer)
    {
        var values = new List<(string, int)>();
        if (explorer.ShowFileExtensions is { } extensions)
            values.Add(("HideFileExt", extensions ? 0 : 1));
        if (explorer.ShowHiddenFiles is { } hidden)
        {
            values.Add(("Hidden", hidden ? 1 : 2));
        }

        // Sem pedido explícito, arquivos protegidos do sistema (como desktop.ini) continuam ocultos.
        if (explorer.ShowProtectedFiles is { } superHidden)
            values.Add(("ShowSuperHidden", superHidden ? 1 : 0));
        else if (explorer.ShowHiddenFiles == true)
            values.Add(("ShowSuperHidden", 0));

        if (explorer.OpenExplorerToThisPc is { } thisPc)
            values.Add(("LaunchTo", thisPc ? 1 : 2));
        return values;
    }

    public async Task<OperationResult> ApplyPowerPlanAsync(PowerPlan plan, CancellationToken cancellationToken = default)
    {
        var id = plan switch
        {
            PowerPlan.HighPerformance => "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c",
            PowerPlan.PowerSaver => "a1841308-3541-4fab-bc81-f71556f20b4a",
            _ => "381b4222-f694-41f0-9685-ff5bb260df2e",
        };
        var powercfg = System32("powercfg.exe");
        var list = await processes.RunAsync(new(powercfg, ["/list"], Timeout: Timeout), cancellationToken).ConfigureAwait(false);
        if (list.ExitCode != 0 || list.TimedOut)
            return Failed("não foi possível listar os planos de energia.", list);
        // Equipamentos com Modern Standby costumam ter só o plano Equilibrado.
        if (!list.StandardOutput.Contains(id, StringComparison.OrdinalIgnoreCase))
            return Warning("este computador não oferece o plano de energia escolhido; nada foi alterado.");

        var set = await processes.RunAsync(new(powercfg, ["/setactive", id], Timeout: Timeout), cancellationToken).ConfigureAwait(false);
        return set.ExitCode == 0 && !set.TimedOut ? OperationResult.Ok() : Failed("o plano de energia não foi ativado.", set);
    }

    public async Task<OperationResult> ApplyLongPathsAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        var value = enabled ? "1" : "0";
        // Já está como o perfil pede: não incomodar com o pedido de administrador.
        if (registry.GetString(RegistryHive.LocalMachine, FileSystemKey, "LongPathsEnabled") == value)
            return OperationResult.Ok();

        return await RunElevatedAsync(System32("reg.exe"),
            ["add", @"HKLM\" + FileSystemKey, "/v", "LongPathsEnabled", "/t", "REG_DWORD", "/d", value, "/f"],
            "caminhos longos não foram alterados.", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Somente adaptadores físicos ativos e com gateway: VPNs e redes virtuais ficam como estão.</summary>
    public async Task<OperationResult> ApplyDnsAsync(DnsSection dns, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dns);
        if (dns.Preset is not { } preset)
            return OperationResult.Ok();

        string[] servers = preset switch
        {
            DnsPreset.Cloudflare => ["1.1.1.1", "1.0.0.1", "2606:4700:4700::1111", "2606:4700:4700::1001"],
            DnsPreset.Google => ["8.8.8.8", "8.8.4.4", "2001:4860:4860::8888", "2001:4860:4860::8844"],
            DnsPreset.Quad9 => ["9.9.9.9", "149.112.112.112", "2620:fe::fe", "2620:fe::9"],
            DnsPreset.Custom => [.. new[] { dns.Primary, dns.Secondary }.Where(a => !string.IsNullOrEmpty(a))!],
            _ => [],
        };
        // Os endereços entram num script: só passam os reconhecidos como IP.
        if (preset == DnsPreset.Custom && (servers.Length == 0 || !servers.All(ProvisioningProfileValidator.IsDnsAddress)))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "endereço de DNS inválido.");

        var change = preset == DnsPreset.Automatic
            ? "-ResetServerAddresses"
            : "-ServerAddresses " + string.Join(",", servers.Select(a => $"'{IPAddress.Parse(a)}'"));
        var script = "$ErrorActionPreference='Stop'; "
            + "$adapters = @(Get-NetAdapter -Physical | Where-Object { $_.Status -eq 'Up' -and "
            + "(Get-NetRoute -InterfaceIndex $_.ifIndex -DestinationPrefix '0.0.0.0/0','::/0' -ErrorAction SilentlyContinue) }); "
            + "if ($adapters.Count -eq 0) { exit 3 }; "
            + $"$adapters | ForEach-Object {{ Set-DnsClientServerAddress -InterfaceIndex $_.ifIndex {change} }}";

        var result = await RunElevatedAsync(PowerShellPath, ["-NoProfile", "-NonInteractive", "-Command", script],
            "o DNS não foi alterado.", cancellationToken).ConfigureAwait(false);
        return result.NativeExitCode == 3
            ? new(OperationStatus.PartialSuccess, OperationErrorCode.NetworkUnavailable, "nenhum adaptador de rede físico conectado; o DNS não mudou.")
            : result;
    }

    // Num processo com Bypass (primeiro logon), Set-ExecutionPolicy grava e mesmo assim lança erro, porque o escopo
    // Process tem prioridade. Vale o que ficou gravado no escopo do usuário.
    private const string ExecutionPolicyScript =
        "try { Set-ExecutionPolicy -ExecutionPolicy RemoteSigned -Scope CurrentUser -Force } catch { }; "
        + "if ((Get-ExecutionPolicy -Scope CurrentUser) -ne 'RemoteSigned') { exit 1 }";

    public async Task<OperationResult> ApplyExecutionPolicyAsync(CancellationToken cancellationToken = default)
    {
        var run = await processes.RunAsync(new(PowerShellPath,
            ["-NoProfile", "-NonInteractive", "-Command", ExecutionPolicyScript],
            Timeout: Timeout, CloseStandardInput: true), cancellationToken).ConfigureAwait(false);
        return run.ExitCode == 0 && !run.TimedOut ? OperationResult.Ok() : Failed("a política do PowerShell não foi alterada.", run);
    }

    private async Task<OperationResult> RunElevatedAsync(
        string fileName, string[] arguments, string failure, CancellationToken cancellationToken)
    {
        var prepared = await elevation.PrepareAsync(fileName, arguments, cancellationToken).ConfigureAwait(false);
        if (prepared.Value is not { } command)
            return OperationResult.Fail(prepared.ErrorCode, prepared.Message ?? "é preciso executar como administrador.");

        var run = await processes.RunAsync(new(command.FileName, command.Arguments, Timeout: Timeout, CloseStandardInput: true),
            cancellationToken).ConfigureAwait(false);
        return run.ExitCode == 0 && !run.TimedOut ? OperationResult.Ok() : Failed(failure, run);
    }

    private static OperationResult Failed(string message, ProcessRunResult run) =>
        OperationResult.Fail(OperationErrorCode.ProcessNonZeroExit, message, run.ExitCode);

    private static OperationResult Warning(string message) => new(OperationStatus.PartialSuccess, Message: message);
}
