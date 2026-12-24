using WinProvision.Contracts.Operations;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;

namespace WinProvision.Platform.Leftovers;

/// <summary>Remove só os itens escolhidos, revalidando cada um (BLOCO-392).</summary>
public sealed class LeftoverRemover(LeftoverScanner scanner, ILeftoverSystem system, IProcessRunner runner,
    IElevationService elevation, string backupDirectory)
{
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
                else if (!item.NeedsAdministrator && !Path.Exists(item.Target))
                    results.Add(new(item, true));
                else if (!await scanner.StillValidAsync(snapshot, item, cancellationToken).ConfigureAwait(false))
                    results.Add(new(item, false, "O item mudou."));
                else
                    results.Add(await RemoveOneAsync(item, cancellationToken).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                results.Add(new(item, false, ex.Message));
            }
        }

        return results;
    }

    // Continua indo para a Lixeira, só que por um processo elevado.
    private async Task<LeftoverRemoval> RecycleElevatedAsync(Leftover item, CancellationToken cancellationToken)
    {
        var method = item.Kind == LeftoverKind.Folder ? "DeleteDirectory" : "DeleteFile";
        var script = "Add-Type -AssemblyName Microsoft.VisualBasic; [Microsoft.VisualBasic.FileIO.FileSystem]::"
            + $"{method}({Literal(item.Target)}, 'OnlyErrorDialogs', 'SendToRecycleBin')";
        var command = await elevation.PrepareAsync(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"),
            ["-NoProfile", "-NonInteractive", "-Command", script], cancellationToken).ConfigureAwait(false);
        if (command.Value is null)
            return new(item, false, command.Message);

        var run = await runner.RunAsync(new ProcessRunOptions(command.Value.FileName, command.Value.Arguments), cancellationToken)
            .ConfigureAwait(false);
        return run.ExitCode == 0 && !Path.Exists(item.Target)
            ? new(item, true)
            : new(item, false, "Não foi possível remover (arquivo em uso ou permissão negada).");
    }

    // Texto literal do PowerShell: todas as aspas simples, inclusive as tipográficas, são dobradas.
    internal static string Literal(string text)
    {
        foreach (var quote in "'\u2018\u2019\u201A\u201B")
            text = text.Replace(quote.ToString(), new string(quote, 2), StringComparison.Ordinal);
        return $"'{text}'";
    }

    private async Task<LeftoverRemoval> RemoveOneAsync(Leftover item, CancellationToken cancellationToken)
    {
        if (!item.NeedsAdministrator)
        {
            if (system.Recycle(item.Target))
                return new(item, true);

            // Fora do perfil do usuário (Program Files, menu Iniciar comum) falta permissão: repete como administrador.
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return LeftoverRules.IsInside(item.Target, profile)
                ? new(item, false, "Não foi possível enviar para a Lixeira (arquivo em uso).")
                : await RecycleElevatedAsync(item, cancellationToken).ConfigureAwait(false);
        }

        Directory.CreateDirectory(backupDirectory);
        var backup = Path.Combine(backupDirectory,
            $"{DateTime.Now:yyyyMMdd-HHmmss}-{string.Concat(item.Target.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries))}");

        // Sem cópia de segurança não se apaga.
        var service = item.Kind == LeftoverKind.Service;
        var export = await runner.RunAsync(service
                ? new ProcessRunOptions(WindowsLeftoverSystem.SystemTool("reg.exe"),
                    ["export", $@"HKLM\SYSTEM\CurrentControlSet\Services\{item.Target}", backup + ".reg", "/y"])
                : new ProcessRunOptions(WindowsLeftoverSystem.SystemTool("schtasks.exe"), ["/query", "/tn", item.Target, "/xml"]),
            cancellationToken).ConfigureAwait(false);
        if (export.ExitCode != 0)
            return new(item, false, "Não foi possível fazer a cópia de segurança.");
        if (!service)
            await File.WriteAllTextAsync(backup + ".xml", export.StandardOutput, cancellationToken).ConfigureAwait(false);

        var command = await elevation.PrepareAsync(
            WindowsLeftoverSystem.SystemTool(service ? "sc.exe" : "schtasks.exe"),
            service ? ["delete", item.Target] : ["/delete", "/tn", item.Target, "/f"],
            cancellationToken).ConfigureAwait(false);
        if (command.Value is null)
            return new(item, false, command.Message);

        var run = await runner.RunAsync(new ProcessRunOptions(command.Value.FileName, command.Value.Arguments), cancellationToken)
            .ConfigureAwait(false);
        return run.ExitCode == 0 ? new(item, true) : new(item, false, $"Falhou com código {run.ExitCode}.");
    }
}
