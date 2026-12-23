// Ajustes trazidos do WinProvision Orchestrator em WPF (MIT).
using System.Text.RegularExpressions;
using Microsoft.Win32;
using WinProvision.Contracts.Operations;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Core.Storage;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>Tela e suspensão, data e hora, informações OEM e nome do computador.</summary>
public sealed partial class MachineSettingsApplier(
    IRegistryService registry, IProcessRunner processes, IElevationService elevation, Func<string>? currentName = null)
{
    public const string OemKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\OEMInformation";

    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

    private readonly Func<string> _currentName = currentName ?? (() => Environment.MachineName);

    private static string PowerShellPath => Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");

    public async Task<OperationResult> ApplyPowerTimeoutsAsync(PowerTimeoutsSection section, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(section);
        var powercfg = Path.Combine(Environment.SystemDirectory, "powercfg.exe");
        (string Setting, int? Minutes)[] changes =
        [
            ("monitor-timeout-ac", section.DisplayOnAc), ("monitor-timeout-dc", section.DisplayOnBattery),
            ("standby-timeout-ac", section.SleepOnAc), ("standby-timeout-dc", section.SleepOnBattery),
        ];
        foreach (var (setting, minutes) in changes)
        {
            if (minutes is not { } value)
                continue;
            var run = await processes.RunAsync(new(powercfg, ["/change", setting, value.ToString(System.Globalization.CultureInfo.InvariantCulture)],
                Timeout: Timeout), cancellationToken).ConfigureAwait(false);
            if (run.ExitCode != 0 || run.TimedOut)
                return OperationResult.Fail(OperationErrorCode.ProcessNonZeroExit, "o tempo de tela ou suspensão não foi alterado.", run.ExitCode);
        }

        return OperationResult.Ok();
    }

    public Task<OperationResult> ApplyClockAsync(ClockSection clock, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var script = "$ErrorActionPreference='Stop'";
        // A fonte NTP ou de domínio já configurada é mantida.
        if (clock.AutomaticTime == true)
            script += "; Set-Service -Name W32Time -StartupType Automatic; Start-Service -Name W32Time; "
                + "w32tm.exe /resync /rediscover; if ($LASTEXITCODE -ne 0) { exit 4 }";
        // 3 = início por gatilho; a permissão de localização do usuário é preservada.
        if (clock.AutomaticTimeZone == true)
            script += @"; Set-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Services\tzautoupdate' -Name Start -Value 3; "
                + "Start-Service -Name tzautoupdate";

        return clock.AutomaticTime == true || clock.AutomaticTimeZone == true
            ? RunPowerShellAsync(script, "a data e hora automáticas não foram ativadas.", cancellationToken)
            : Task.FromResult(OperationResult.Ok());
    }

    public Task<OperationResult> ApplyOemAsync(OemSection oem, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(oem);
        (string Name, string? Value)[] wanted =
        [
            ("Manufacturer", oem.Manufacturer), ("Model", oem.Model),
            ("SupportURL", oem.SupportUrl), ("SupportPhone", oem.SupportPhone),
        ];
        // Já está como o perfil pede: não incomodar com o pedido de administrador.
        var changes = wanted.Where(item => !string.IsNullOrWhiteSpace(item.Value)
            && registry.GetString(RegistryHive.LocalMachine, OemKey, item.Name) != item.Value).ToList();
        if (changes.Count == 0)
            return Task.FromResult(OperationResult.Ok());

        var script = $"$ErrorActionPreference='Stop'; $key='HKLM:\\{OemKey}'; if (-not (Test-Path $key)) {{ New-Item -Path $key -Force | Out-Null }}"
            + string.Concat(changes.Select(item => $"; Set-ItemProperty -LiteralPath $key -Name {item.Name} -Value {Quote(item.Value!)}"));
        return RunPowerShellAsync(script, "as informações OEM não foram gravadas.", cancellationToken);
    }

    public async Task<OperationResult> ApplyComputerNameAsync(string name, CancellationToken cancellationToken = default)
    {
        if (!IsComputerName(name))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "nome de computador inválido.");
        if (string.Equals(name, _currentName(), StringComparison.OrdinalIgnoreCase))
            return OperationResult.Ok();

        var result = await RunPowerShellAsync($"$ErrorActionPreference='Stop'; Rename-Computer -NewName {Quote(name)} -Force",
            "o computador não foi renomeado.", cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? OperationResult.RebootRequired($"o nome {name} vale depois de reiniciar.") : result;
    }

    /// <summary>De 1 a 15 letras, números ou hífens, sem ser só números nem começar ou terminar com hífen.</summary>
    public static bool IsComputerName(string? name) =>
        name is not null && ComputerNamePattern().IsMatch(name) && !name.All(char.IsAsciiDigit);

    // O PowerShell também trata as aspas curvas como aspas simples: todas são dobradas.
    private static string Quote(string value) => "'" + SingleQuotes().Replace(value, "$0$0") + "'";

    private async Task<OperationResult> RunPowerShellAsync(string script, string failure, CancellationToken cancellationToken)
    {
        var prepared = await elevation.PrepareAsync(PowerShellPath,
            ["-NoProfile", "-NonInteractive", "-Command", script], cancellationToken).ConfigureAwait(false);
        if (prepared.Value is not { } command)
            return OperationResult.Fail(prepared.ErrorCode, prepared.Message ?? "é preciso executar como administrador.");

        var run = await processes.RunAsync(new(command.FileName, command.Arguments, Timeout: Timeout, CloseStandardInput: true),
            cancellationToken).ConfigureAwait(false);
        return run.ExitCode == 0 && !run.TimedOut
            ? OperationResult.Ok()
            : OperationResult.Fail(OperationErrorCode.ProcessNonZeroExit, failure, run.ExitCode);
    }

    [GeneratedRegex(@"\A(?!-)[A-Za-z0-9-]{1,15}(?<!-)\z")]
    private static partial Regex ComputerNamePattern();

    [GeneratedRegex("['\u2018\u2019\u201A\u201B]")]
    private static partial Regex SingleQuotes();
}
