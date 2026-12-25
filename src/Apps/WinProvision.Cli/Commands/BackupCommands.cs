using System.Diagnostics;
using System.Globalization;
using WinProvision.Contracts.Auth;
using WinProvision.Contracts.Gist;
using WinProvision.Cli.Output;
using WinProvision.Cli.Parsing;
using WinProvision.Contracts.Operations;
using WinProvision.Platform.CloudBackup;
using WinProvision.Cli.Runtime;
using static WinProvision.Cli.Commands.CliContext;

namespace WinProvision.Cli.Commands;

/// <summary>Backup local e em Gist.</summary>
internal sealed class BackupCommands(CliContext context)
{
    private readonly CliServices services = context.Services;
    private readonly TextWriter stderr = context.Stderr;

    /// <summary>
    /// Backup: <c>backup local|gist &lt;ação&gt;</c>. O token do GitHub fica no DPAPI e nunca aparece na saída.
    /// </summary>
    public async Task<int> BackupAsync(CliArguments cli, CancellationToken ct)
    {
        var command = $"backup {cli.Subcommand}";
        if (services is not { Backup: { } backup, GitHubAuth: { } auth, Gists: { } gists })
        {
            return context.Emit(cli, command, ExitCodes.Failure, StatusFor(ExitCodes.Failure), null, null,
                [new CliFailure("backup", nameof(OperationErrorCode.ProviderUnavailable), "backup indisponível.")]);
        }

        var slot = cli.Value("slot") is { } raw ? int.Parse(raw, CultureInfo.InvariantCulture) : 0;
        switch (cli.Subcommand)
        {
            case "local push":
                return EmitBackup(cli, command, "local",
                    await context.RunActivityAsync(cli, "Criando backup local", () => backup.LocalBackupAsync(ct)));
            case "local list":
            {
                var listed = await context.RunActivityAsync(cli, "Listando backups locais", () => backup.ListLocalBackupsAsync(ct));
                if (!listed.IsSuccess || listed.Value is null)
                    return EmitBackup(cli, command, "local", listed);

                return EmitItems(cli, command, listed.Value
                    .Select(file => new CliItem("local-backup", null, file.Name, null, null, null, "saved",
                        $"{file.CreatedAt:yyyy-MM-dd HH:mm} UTC · {file.SizeBytes} bytes"))
                    .ToList());
            }
            case "local status":
            case "gist status":
            {
                var state = await auth.GetStateAsync(ct);
                if (!state.IsSuccess)
                    return EmitBackup(cli, command, "estado", state);

                var signedIn = state.Value == GitHubAuthState.SignedIn;
                var login = signedIn ? (await auth.GetProfileAsync(cancellationToken: ct)).Value?.Login : null;
                return EmitItems(cli, command,
                [
                    new("login", null, login ?? "github", null, null, null, signedIn ? "logged-in" : "logged-out", null),
                    new("local", null, await backup.LocalDirectoryAsync(ct), null, null, null, "directory", null),
                ]);
            }
            case "gist login":
            {
                var code = await auth.BeginSignInAsync(ct);
                if (!code.IsSuccess || code.Value is null)
                    return EmitBackup(cli, command, "GitHub", code);

                stderr.WriteLine($"Abra {code.Value.VerificationUri.AbsoluteUri} e digite o código {code.Value.UserCode}");
                Process.Start(new ProcessStartInfo(code.Value.VerificationUri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
                var user = await auth.CompleteSignInAsync(code.Value, ct);
                return EmitBackup(cli, command, "GitHub", user.IsSuccess
                    ? OperationResult.Ok($"login concluído na conta '{user.Value!.Login}'.")
                    : user);
            }
            case "gist logout":
            {
                var removed = await auth.SignOutAsync(ct);
                return EmitBackup(cli, command, "GitHub", removed.IsSuccess
                    ? OperationResult.Ok("login removido deste computador; os Gists não foram apagados.")
                    : removed);
            }
            case "gist list":
            {
                var listed = await context.RunActivityAsync(cli, "Listando backups em Gist", () => gists.ListSlotsAsync(ct));
                if (!listed.IsSuccess || listed.Value is null)
                    return EmitBackup(cli, command, "Gist", listed);

                return EmitItems(cli, command, listed.Value
                    .Select(item => new CliItem("gist-backup", null, item.Name, null, null, null, "remote",
                        $"slot {item.SlotNumber} · {item.Kind} · {item.UpdatedAt:yyyy-MM-dd HH:mm} UTC · {item.SizeBytes} bytes"))
                    .ToList());
            }
            case "gist push":
                return EmitBackup(cli, command, "Gist",
                    await context.RunActivityAsync(cli, "Enviando backup para o GitHub", () =>
                        slot > 0 ? gists.UpdateSlotAsync(slot, ct)
                        : cli.Value("name") is { } name ? gists.CreateBackupAsync(name, GistBackupKind.Full, ct)
                        : backup.CloudBackupAsync(ct)));
            case "gist delete":
                return EmitBackup(cli, command, "Gist",
                    await context.RunActivityAsync(cli, "Removendo backup em Gist", () => gists.DeleteSlotAsync(slot, ct)));
            default:
                return await PullGistBackupAsync(cli, command, slot, backup, gists, ct);
        }
    }

    /// <summary>
    /// Restaura as configurações do slot e grava a coleção como <c>.ubundle</c>; a instalação segue por <c>import</c>.
    /// </summary>
    private async Task<int> PullGistBackupAsync(CliArguments cli, string command, int slot, IBackupService backup,
        IGistBackupService gists, CancellationToken ct)
    {
        var restored = await context.RunActivityAsync(cli, "Baixando backup do GitHub", () => gists.RestoreSlotAsync(slot, ct));
        if (!restored.IsSuccess || restored.Value is null)
            return EmitBackup(cli, command, "Gist", restored);

        var settingsNote = restored.Value.SettingsJson is null ? "" : "configurações restauradas. ";
        if (restored.Value.PackagesJson is not { } packagesJson)
            return EmitBackup(cli, command, "Gist", OperationResult.Ok(settingsNote.Trim()));

        var directory = await backup.LocalDirectoryAsync(ct);
        var path = Path.Combine(directory, $"slot {slot} (nuvem).ubundle");
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(path, packagesJson, ct);
        return context.Emit(cli, command, ExitCodes.Success, StatusName(OperationStatus.Success),
            $"{settingsNote}Para instalar os programas: winprovision import \"{path}\".",
            [new("restore", null, "packages", null, null, null, "saved", path)]);
    }

    private int EmitItems(CliArguments cli, string command, IReadOnlyList<CliItem> items) =>
        context.Emit(cli, command, ExitCodes.Success, StatusName(OperationStatus.Success), null, [.. items]);

    /// <summary>Resultado de uma ação de backup: a mensagem de sucesso vem do serviço, não um texto genérico.</summary>
    private int EmitBackup(CliArguments cli, string command, string subject, OperationResult result)
    {
        var code = ExitCodes.From(result);
        if (result.IsSuccess)
            return context.Emit(cli, command, code, StatusName(result.Status), result.Message ?? $"{command} concluído: {subject}.");

        return context.Emit(cli, command, code, StatusName(result.Status), null, null, [FailureOf(subject, result)]);
    }
}
