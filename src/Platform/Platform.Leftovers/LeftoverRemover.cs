using System.Text;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;

namespace WinProvision.Platform.Leftovers;

/// <summary>Remove só os itens escolhidos, revalidando cada um (BLOCO-392).</summary>
public sealed class LeftoverRemover(LeftoverScanner scanner, ILeftoverSystem system, IProcessRunner runner,
    IElevationService elevation, string backupDirectory, Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    private static readonly TimeSpan ToolTimeout = TimeSpan.FromMinutes(1);
    // Inclui o tempo de resposta ao pedido de administrador.
    private static readonly TimeSpan ElevatedTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ServiceStopTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ServicePollInterval = TimeSpan.FromMilliseconds(500);

    // Logo depois da desinstalação, o antivírus, o Explorer ou o próprio desinstalador ainda seguram arquivos.
    private static readonly TimeSpan[] RetryDelays =
        [TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)];

    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    public async Task<IReadOnlyList<LeftoverRemoval>> RemoveAsync(LeftoverSnapshot snapshot, IReadOnlyList<Leftover> chosen,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(chosen);

        var results = new List<LeftoverRemoval>(chosen.Count);
        // Serviços e tarefas primeiro: eles seguram os arquivos da pasta. Pastas por último.
        foreach (var item in chosen.OrderByDescending(item => item.NeedsAdministrator).ThenByDescending(item => item.Kind == LeftoverKind.Shortcut))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (!snapshot.Items.Contains(item))
                    results.Add(new(item, false, "O item não faz parte do inventário."));
                // O desinstalador pode ter terminado de apagar enquanto o usuário escolhia: é o resultado pedido.
                else if (await IsGoneAsync(item, cancellationToken).ConfigureAwait(false))
                    results.Add(new(item, true));
                else if (!await scanner.StillValidAsync(snapshot, item, cancellationToken).ConfigureAwait(false))
                    results.Add(new(item, false, "O item mudou."));
                else
                    results.Add(await RemoveOneAsync(item, cancellationToken).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                results.Add(!item.NeedsAdministrator && !Path.Exists(item.Target) ? new(item, true) : new(item, false, ex.Message));
            }
        }

        return results;
    }

    /// <summary>O item já não existe: repetir a limpeza não é erro.</summary>
    private async Task<bool> IsGoneAsync(Leftover item, CancellationToken cancellationToken)
    {
        switch (item.Kind)
        {
            case LeftoverKind.Service:
                return system.ServiceState(item.Target) == LeftoverServiceState.Missing;
            case LeftoverKind.ScheduledTask:
                var tasks = await system.TasksAsync(cancellationToken).ConfigureAwait(false);
                // Lista vazia é falha de leitura, e uma tarefa sem comando não aparece nela: a consulta direta confirma.
                return tasks.Count > 0 && tasks.All(task => task.Name != item.Target)
                    && await RunAsync("schtasks.exe", ["/query", "/tn", item.Target], cancellationToken).ConfigureAwait(false)
                        is { TimedOut: false, ExitCode: not 0 };
            default:
                return !Path.Exists(item.Target);
        }
    }

    private Task<ProcessRunResult> RunAsync(string tool, IReadOnlyList<string> arguments, CancellationToken cancellationToken) =>
        runner.RunAsync(new ProcessRunOptions(WindowsLeftoverSystem.SystemTool(tool), arguments, Timeout: ToolTimeout), cancellationToken);

    /// <summary>Resultado nulo quando a elevação foi recusada; a mensagem diz por quê.</summary>
    private async Task<(ProcessRunResult? Run, string? Error)> RunElevatedAsync(string fileName, IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        var command = await elevation.PrepareAsync(fileName, arguments, cancellationToken).ConfigureAwait(false);
        if (command.Value is null)
            return (null, command.Message ?? "Permissão de administrador não concedida.");

        var run = await runner.RunAsync(
            new ProcessRunOptions(command.Value.FileName, command.Value.Arguments, Timeout: ElevatedTimeout), cancellationToken)
            .ConfigureAwait(false);
        if (run.TimedOut)
            return (run, "Tempo esgotado.");
        return run.ExitCode == ElevatorCommandLine.ErrorExitCode && ElevatorCommandLine.IsElevator(command.Value.FileName)
            ? (run, WithDetail("Permissão de administrador não concedida.", run))
            : (run, null);
    }

    private static string WithDetail(string message, ProcessRunResult run)
    {
        var detail = $"{run.StandardError}\n{run.StandardOutput}".Split('\n').Select(line => line.Trim())
            .FirstOrDefault(line => line.Length > 0);
        return detail is null ? message : $"{message} {detail}";
    }

    private async Task<LeftoverRemoval> RecycleAsync(Leftover item, CancellationToken cancellationToken)
    {
        // Fora do perfil do usuário (Program Files, menu Iniciar comum) falta permissão: repete como administrador.
        var outside = !LeftoverRules.IsInside(item.Target, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        var code = system.Recycle(item.Target);
        foreach (var wait in RetryDelays)
        {
            if (code == 0 || LeftoverErrors.IsPathTooLong(code) || (outside && LeftoverErrors.IsAccessDenied(code)))
                break;

            await _delay(wait, cancellationToken).ConfigureAwait(false);
            code = Path.Exists(item.Target) ? system.Recycle(item.Target) : 0;
        }

        if (code != 0 && outside && !LeftoverErrors.IsPathTooLong(code) && !LeftoverErrors.IsInUse(code))
        {
            var (run, error) = await RunElevatedAsync(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"),
                ["-NoProfile", "-NonInteractive", "-OutputFormat", "Text", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(RecycleScript(item.Target)))],
                cancellationToken).ConfigureAwait(false);
            if (!Path.Exists(item.Target))
                return new(item, true);
            if (error is not null || run is null)
                return new(item, false, error);
            if (run.ExitCode == ScriptFailed)
                return new(item, false, WithDetail("O PowerShell não concluiu a remoção.", run));
            // Saiu com zero, mas o item voltou a existir.
            code = run.ExitCode == 0 ? LeftoverErrors.Interrupted : run.ExitCode;
        }

        if (code == 0)
            return new(item, true);

        var lockers = LeftoverErrors.IsPathTooLong(code)
            ? [] : await system.LockersAsync(item.Target, cancellationToken).ConfigureAwait(false);
        var cause = LeftoverErrors.Describe(code);
        return new(item, false, lockers.Count == 0 ? cause : $"{cause} Em uso por: {string.Join(", ", lockers)}.");
    }

    /// <summary>Saída do PowerShell quando o próprio script falha.</summary>
    private const int ScriptFailed = 1;

    // A mesma chamada de WindowsLeftoverSystem.RecycleCode, com as mesmas novas tentativas, em um processo elevado.
    // As caixas de erro do Windows ficam desligadas: abertas por um processo oculto, elas prenderiam a limpeza.
    private const string RecycleBody = """
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        Add-Type -TypeDefinition @'
        using System;
        using System.Runtime.InteropServices;
        public static class WpRecycle {
            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct Operation { public IntPtr Window; public uint Function; public IntPtr From; public IntPtr To; public ushort Flags; public int Aborted; public IntPtr Names; public IntPtr Title; }
            [DllImport("shell32.dll", EntryPoint = "SHFileOperationW")] static extern int SHFileOperation(ref Operation operation);
            public static int Run(string path) {
                IntPtr from = Marshal.StringToHGlobalUni(path + "\0");
                try {
                    Operation operation = new Operation();
                    operation.Function = 3;
                    operation.From = from;
                    operation.Flags = 0x454;
                    int code = SHFileOperation(ref operation);
                    return code == 0 && operation.Aborted != 0 ? 0x75 : code;
                } finally { Marshal.FreeHGlobal(from); }
            }
        }
        '@
        $code = 0
        foreach ($wait in 0, 250, 500, 1000, 2000) {
            Start-Sleep -Milliseconds $wait
            if (-not (Test-Path -LiteralPath $path)) { exit 0 }
            $code = [WpRecycle]::Run($path)
            if ($code -eq 0 -and (Test-Path -LiteralPath $path)) { $code = 0x75 }
            if ($code -in 0, 0x79, 0x81, 0xB7, 206) { break }
        }
        exit $code
        """;

    // O caminho vai em Base64: nada vindo de fora vira código.
    internal static string RecycleScript(string path) =>
        $"$path = [System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{Convert.ToBase64String(Encoding.UTF8.GetBytes(path))}'))\n"
        + RecycleBody;

    private async Task<LeftoverRemoval> RemoveOneAsync(Leftover item, CancellationToken cancellationToken)
    {
        if (!item.NeedsAdministrator)
            return await RecycleAsync(item, cancellationToken).ConfigureAwait(false);

        Directory.CreateDirectory(backupDirectory);
        var backup = Path.Combine(backupDirectory,
            $"{DateTime.Now:yyyyMMdd-HHmmss}-{string.Concat(item.Target.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries))}");

        // Sem cópia de segurança não se apaga.
        var service = item.Kind == LeftoverKind.Service;
        var export = await (service
            ? RunAsync("reg.exe", ["export", $@"HKLM\SYSTEM\CurrentControlSet\Services\{item.Target}", backup + ".reg", "/y"], cancellationToken)
            : RunAsync("schtasks.exe", ["/query", "/tn", item.Target, "/xml"], cancellationToken)).ConfigureAwait(false);
        if (export.TimedOut || export.ExitCode != 0)
            return new(item, false, WithDetail("Não foi possível fazer a cópia de segurança.", export));
        if (!service)
            await File.WriteAllTextAsync(backup + ".xml", export.StandardOutput, cancellationToken).ConfigureAwait(false);

        if (service && await StopServiceAsync(item, cancellationToken).ConfigureAwait(false) is { } stopError)
            return new(item, false, stopError);

        var (run, error) = await RunElevatedAsync(
            WindowsLeftoverSystem.SystemTool(service ? "sc.exe" : "schtasks.exe"),
            service ? ["delete", item.Target] : ["/delete", "/tn", item.Target, "/f"],
            cancellationToken).ConfigureAwait(false);
        // Já marcado para exclusão: o Windows termina quando o último programa soltar o serviço.
        if (error is null && (run!.ExitCode == 0 || (service && run.ExitCode == LeftoverErrors.ServiceMarkedForDelete)))
            return new(item, true);
        if (await IsGoneAsync(item, cancellationToken).ConfigureAwait(false))
            return new(item, true);
        return new(item, false, error ?? (service
            ? LeftoverErrors.Describe(run!.ExitCode)
            : WithDetail($"Falhou com código {run!.ExitCode}.", run)));
    }

    /// <summary>Um serviço apagado em execução segue rodando e segura a pasta. Nulo quando parou ou já não existe.</summary>
    private async Task<string?> StopServiceAsync(Leftover item, CancellationToken cancellationToken)
    {
        if (system.ServiceState(item.Target) is LeftoverServiceState.Stopped or LeftoverServiceState.Missing)
            return null;

        var (run, error) = await RunElevatedAsync(WindowsLeftoverSystem.SystemTool("sc.exe"), ["stop", item.Target], cancellationToken)
            .ConfigureAwait(false);
        if (error is not null)
            return error;
        if (run!.ExitCode is LeftoverErrors.ServiceNotActive or LeftoverErrors.ServiceMissing)
            return null;
        // ServiceBusy: já está parando ou iniciando.
        if (run.ExitCode is not (0 or LeftoverErrors.ServiceBusy))
            return $"Não foi possível parar o serviço. {LeftoverErrors.Describe(run.ExitCode)}";

        for (var waited = TimeSpan.Zero; waited < ServiceStopTimeout; waited += ServicePollInterval)
        {
            if (system.ServiceState(item.Target) is LeftoverServiceState.Stopped or LeftoverServiceState.Missing)
                return null;
            await _delay(ServicePollInterval, cancellationToken).ConfigureAwait(false);
        }

        // Sem acesso à consulta, vale o que o sc.exe respondeu.
        return system.ServiceState(item.Target) == LeftoverServiceState.Unknown ? null
            : $"O serviço não parou em {ServiceStopTimeout.TotalSeconds:0} segundos.";
    }
}
