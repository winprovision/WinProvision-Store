using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using WinProvision.Contracts.Operations;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>
/// Grava os <see cref="NewUserItem"/> no perfil Default (<c>C:\Users\Default\NTUSER.DAT</c>) num único PowerShell
/// elevado, que carrega o hive, grava e o descarrega mesmo quando um item falha. O que roda no primeiro logon fica num
/// script em Arquivos de Programas (só administradores alteram), chamado pelo <c>RunOnce</c> do perfil Default.
/// </summary>
public sealed class NewUsersApplier(IProcessRunner processes, IElevationService elevation, string? targetDirectory = null)
{
    public const string UnloadStep = "unload";
    public const string CleanupStep = "cleanup";
    public const string RunOnceKey = @"Software\Microsoft\Windows\CurrentVersion\RunOnce";
    public const string RunOnceValue = "WinProvisionNewUser";
    public const string LogonScriptName = "UserOnce.ps1";

    private const string Marker = "WPNU:";
    private const string Skipped = "SKIP";

    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(10);

    private readonly string _root = targetDirectory ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WinProvision", "NewUsers");

    /// <summary>
    /// Um resultado por item, na mesma ordem; a falha ao descarregar o hive vem como item extra. Sem nada para o primeiro
    /// logon, o <c>RunOnce</c> e o script de uma aplicação anterior são removidos (etapa <c>cleanup</c>).
    /// </summary>
    public async Task<IReadOnlyList<(NewUserItem Item, OperationResult Result)>> ApplyAsync(
        IReadOnlyList<NewUserItem> items, IProfileAssets assets, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(assets);
        var results = new OperationResult?[items.Count];
        var work = new List<Work>();
        var temporary = new List<string>();
        var extra = new List<(NewUserItem, OperationResult)>();
        var wallpaperIndex = -1;
        var wallpaperFailed = false;
        try
        {
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (!item.HasWork)
                    continue;
                // Bloquear depois de uma falha prenderia o papel de parede padrão.
                if (item.RequiresWallpaper && wallpaperFailed)
                {
                    results[i] = Warning("o papel de parede falhou; o bloqueio não foi aplicado.");
                    continue;
                }

                if (item.Image is not { } image)
                {
                    work.Add(new(i, item.Hive, item.Logon, item.RequiresWallpaper && wallpaperIndex >= 0 ? wallpaperIndex : null));
                    continue;
                }

                var source = await ImageFiles.ReadAsync(image, assets, cancellationToken).ConfigureAwait(false);
                if (!source.IsSuccess)
                {
                    results[i] = OperationResult.Fail(source.ErrorCode, source.Message!);
                    wallpaperFailed = true;
                    continue;
                }

                var (path, hash, name) = source.Value;
                // O processo elevado não enxerga unidades mapeadas do usuário: a cópia para o disco local é feita antes.
                var staged = Path.Combine(Path.GetTempPath(), $"wp-newusers-{Guid.NewGuid():N}{Path.GetExtension(name)}");
                temporary.Add(staged);
                File.Copy(path, staged);
                var folder = Path.Combine(_root, "Wallpapers");
                var target = Path.Combine(folder, $"{hash[..12]}_{name}");
                wallpaperIndex = i;
                work.Add(new(i, [CopyImage(staged, hash, folder, target)], [WallpaperLogon(target, item.Fit)], null));
            }

            // O script só existe se uma aplicação anterior deixou algo para o primeiro logon.
            var cleanupOnly = work.Count == 0 && File.Exists(Path.Combine(_root, LogonScriptName));
            if (work.Count > 0 || cleanupOnly)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var script = Path.Combine(Path.GetTempPath(), $"wp-newusers-{Guid.NewGuid():N}.ps1");
                temporary.Add(script);
                var content = Encoding.UTF8.GetBytes(BuildScript(work, work.Any(w => items[w.Index].Visual)));
                await File.WriteAllBytesAsync(script, content, cancellationToken).ConfigureAwait(false);
                extra = await RunAsync(script, content, work.Select(w => w.Index).ToList(), results, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            for (var i = 0; i < items.Count; i++)
                if (items[i].HasWork)
                    results[i] ??= OperationResult.Fail(OperationErrorCode.Unknown, $"não foi possível preparar os arquivos: {ex.Message}");
        }
        finally
        {
            foreach (var file in temporary)
                Delete(file);
        }

        return [.. items.Select((item, i) => (item, Combine(item, results[i]))), .. extra];
    }

    // A limpeza não muda o resultado; a cópia de uma imagem somente leitura herda o atributo.
    private static void Delete(string file)
    {
        try
        {
            if (File.Exists(file))
                File.SetAttributes(file, FileAttributes.Normal);
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    // O temporário é do usuário e poderia ser trocado: grava-se exatamente o que teve o hash conferido.
    private static string CopyImage(string staged, string hash, string folder, string target) =>
        $"$bytes = [IO.File]::ReadAllBytes({PowerShellText.Quote(staged)})\n"
        + $"if ([BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash($bytes)).Replace('-', '') -ne '{hash}') {{ throw 'a imagem temporária foi alterada.' }}\n"
        + $"New-Item -ItemType Directory -Path {PowerShellText.Quote(folder)} -Force | Out-Null\n"
        + $"[IO.File]::WriteAllBytes({PowerShellText.Quote(target)}, $bytes)";

    private static OperationResult Combine(NewUserItem item, OperationResult? result)
    {
        if (result is { IsSuccess: false })
            return result;
        if (item.Warning is { } warning)
            return Warning(warning);
        return result ?? OperationResult.Ok();
    }

    /// <summary>Preenche <paramref name="results"/> e devolve as etapas extras (limpeza e descarga do hive).</summary>
    private async Task<List<(NewUserItem, OperationResult)>> RunAsync(
        string script, byte[] content, List<int> indexes, OperationResult?[] results, CancellationToken cancellationToken)
    {
        // Só o conteúdo que o app escreveu é executado: o arquivo temporário é do usuário e poderia ser trocado.
        var bootstrap =
            $"$bytes = [IO.File]::ReadAllBytes({PowerShellText.Quote(script)})\n"
            + "$hash = [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash($bytes)).Replace('-', '')\n"
            + $"if ($hash -ne '{Convert.ToHexString(SHA256.HashData(content))}') {{ exit 1 }}\n"
            + "& ([scriptblock]::Create([Text.Encoding]::UTF8.GetString($bytes)))";
        var fileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        var prepared = await elevation.PrepareAsync(fileName,
            ["-NoProfile", "-NonInteractive", "-OutputFormat", "Text", "-EncodedCommand",
                Convert.ToBase64String(Encoding.Unicode.GetBytes(bootstrap))],
            cancellationToken).ConfigureAwait(false);
        var extra = new List<(NewUserItem, OperationResult)>();
        var cleanup = new NewUserItem(CleanupStep, "remover o script de primeiro logon anterior");
        if (prepared.Value is not { } command)
        {
            var failure = OperationResult.Fail(prepared.ErrorCode, prepared.Message ?? "é preciso executar como administrador.");
            foreach (var i in indexes)
                results[i] = failure;
            if (indexes.Count == 0)
                extra.Add((cleanup, failure));
            return extra;
        }

        // Sem o cancelamento: matar o processo no meio deixaria o hive carregado.
        var run = await processes.RunAsync(
            new(command.FileName, command.Arguments, Timeout: Timeout, CloseStandardInput: true, OemOutput: true),
            CancellationToken.None).ConfigureAwait(false);

        var lines = run.StandardOutput.Split('\n').Select(line => line.Trim())
            .Where(line => line.StartsWith(Marker, StringComparison.Ordinal))
            .Select(line => line[Marker.Length..])
            .ToList();
        var refused = run.ExitCode == ElevatorCommandLine.ErrorExitCode && ElevatorCommandLine.IsElevator(command.FileName);
        foreach (var i in indexes)
            results[i] = Read($"{i}:");

        var cleanupLine = lines.FirstOrDefault(l => l.StartsWith($"{CleanupStep}:", StringComparison.Ordinal));
        // Só com a limpeza, ela é o trabalho todo; junto com outros itens, só a falha vira etapa.
        if (indexes.Count == 0)
            extra.Add((cleanup, Read($"{CleanupStep}:")));
        else if (cleanupLine is { Length: > 0 } && cleanupLine.Length > CleanupStep.Length + 1)
            extra.Add((cleanup, Read($"{CleanupStep}:")));

        var unload = new NewUserItem(UnloadStep, "descarregar o perfil Default");
        if (lines.Contains(UnloadStep))
            extra.Add((unload, OperationResult.Fail(OperationErrorCode.RegistryError,
                $@"o hive continua carregado em HKU\{NewUsersPlan.Mount}; reinicie o computador.")));
        else if (run.TimedOut)
            extra.Add((unload, OperationResult.Fail(OperationErrorCode.RegistryError,
                $@"tempo esgotado: o hive pode ter ficado carregado em HKU\{NewUsersPlan.Mount}; reinicie o computador.")));
        return extra;

        OperationResult Read(string prefix)
        {
            if (refused)
                return OperationResult.Fail(OperationErrorCode.ElevationRequired, "a permissão de administrador não foi concedida.");
            var line = lines.FirstOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal));
            if (line is null)
                return lines.Contains("load")
                    ? OperationResult.Fail(OperationErrorCode.RegistryError, "não foi possível carregar o perfil Default.")
                    : OperationResult.Fail(OperationErrorCode.ProcessNonZeroExit,
                        run.TimedOut ? "tempo esgotado." : $"o PowerShell terminou sem resultado (código {run.ExitCode}).", run.ExitCode);
            return line[prefix.Length..] switch
            {
                "" => OperationResult.Ok(),
                Skipped => Warning("o papel de parede falhou; o bloqueio não foi aplicado."),
                var message => OperationResult.Fail(OperationErrorCode.RegistryError, message),
            };
        }
    }

    private static string WallpaperLogon(string target, WallpaperFit fit)
    {
        var (style, tile) = WallpaperApplier.FitValues(fit);
        var desktop = NewUsersPlan.UserRoot(WallpaperApplier.DesktopKey);
        return string.Join('\n',
            NewUsersPlan.Set(desktop, "WallpaperStyle", PowerShellText.Quote(style), "String"),
            NewUsersPlan.Set(desktop, "TileWallpaper", PowerShellText.Quote(tile), "String"),
            NewUsersPlan.Set(NewUsersPlan.UserRoot(WallpaperApplier.BackgroundKey), "BackgroundType", "0", "DWord"),
            """Add-Type -TypeDefinition 'using System.Runtime.InteropServices; public static class WpWallpaper { [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool SystemParametersInfo(uint action, uint param, string value, uint flags); }'""",
            // SPI_SETDESKWALLPAPER, gravando no perfil e avisando as janelas.
            $"if (-not [WpWallpaper]::SystemParametersInfo(20, 0, {PowerShellText.Quote(target)}, 3)) {{ throw 'o papel de parede não foi aplicado.' }}");
    }

    private sealed record Work(int Index, IReadOnlyList<string> Now, IReadOnlyList<string> Logon, int? After);

    private string BuildScript(List<Work> work, bool visual)
    {
        var script = new StringBuilder();
        script.Append(CultureInfo.InvariantCulture, $$"""
            $ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue'
            $wpHive='HKU\{{NewUsersPlan.Mount}}'
            $userRoot="Registry::$wpHive"
            $wpResults=@{}; $wpLogon=@(); $wpLogonItems=@()
            $wpDefault=(Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList').Default
            $wpReg="$env:SystemRoot\System32\reg.exe"
            if (Test-Path -LiteralPath $userRoot) { & $wpReg unload $wpHive | Out-Null }
            for ($try = 0; $try -lt 20; $try++) {
            & $wpReg load $wpHive (Join-Path $wpDefault 'NTUSER.DAT') | Out-Null
            if ($LASTEXITCODE -eq 0) { break }
            Start-Sleep -Milliseconds 500
            }
            if ($LASTEXITCODE -ne 0) { [Console]::Out.WriteLine('{{Marker}}load'); exit 1 }
            try {

            """);
        foreach (var (index, now, logon, _) in work.Where(w => w.After is null))
        {
            // Cada item num escopo próprio: nada segura chaves do hive depois dele.
            script.Append("try {\n& {\n").AppendJoin('\n', now).Append("\n}\n").Append(CultureInfo.InvariantCulture, $"$wpResults[{index}]=''\n");
            if (logon.Count > 0)
            {
                // Uma falha no primeiro logon não impede os outros ajustes; fica registrada no %TEMP% da conta.
                var block = "try {\n" + string.Join('\n', logon)
                    + "\n} catch { $_ | Out-String | Add-Content -LiteralPath \"$env:TEMP\\WinProvision-NewUser.log\" -ErrorAction SilentlyContinue }";
                script.Append(CultureInfo.InvariantCulture, $"$wpLogon += {PowerShellText.Decode(block)}\n$wpLogonItems += {index}\n");
            }

            script.Append(CultureInfo.InvariantCulture, $"}} catch {{ $wpResults[{index}]=$_.Exception.Message }}\n");
        }

        var logonScript = Path.Combine(_root, LogonScriptName);
        var powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        var command = $"\"{powershell}\" -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File \"{logonScript}\"";
        // O Explorador só relê tema e barra de tarefas ao reiniciar (o Windows o abre de novo sozinho). É ele quem dispara
        // o RunOnce do usuário: com outros valores ainda na fila, derrubá-lo poderia perdê-los, e o ajuste espera o
        // próximo logon.
        var restartExplorer = visual
            ? $"if (-not (Get-Item -LiteralPath 'HKCU:\\{RunOnceKey}' -ErrorAction SilentlyContinue).Property) {{ "
              + "Get-Process -Name explorer -ErrorAction SilentlyContinue | Where-Object SessionId -EQ (Get-Process -Id $PID).SessionId | Stop-Process -Force }"
            : null;
        var lastLine = restartExplorer is null ? string.Empty : $" + {PowerShellText.Quote(restartExplorer)}";
        script.Append(CultureInfo.InvariantCulture, $$"""
            if ($wpLogon) {
            try {
            New-Item -ItemType Directory -Path {{PowerShellText.Quote(_root)}} -Force | Out-Null
            Set-Content -LiteralPath {{PowerShellText.Quote(logonScript)}} -Value (@({{PowerShellText.Quote("$ErrorActionPreference='Stop'")}}) + $wpLogon{{lastLine}}) -Encoding UTF8
            {{NewUsersPlan.Set(NewUsersPlan.HiveRoot(RunOnceKey), RunOnceValue, PowerShellText.Quote(command), "String")}}
            } catch { foreach ($item in $wpLogonItems) { $wpResults[$item]=$_.Exception.Message } }
            } else {
            try {
            {{NewUsersPlan.Delete(RunOnceKey, RunOnceValue)}}
            if (Test-Path -LiteralPath {{PowerShellText.Quote(logonScript)}}) { Remove-Item -LiteralPath {{PowerShellText.Quote(logonScript)}} -Force }
            $wpResults['{{CleanupStep}}']=''
            } catch { $wpResults['{{CleanupStep}}']=$_.Exception.Message }
            }

            """);
        // Depois do registro do primeiro logon: o bloqueio só entra se o papel de parede deu certo.
        foreach (var (index, now, _, after) in work.Where(w => w.After is not null))
        {
            script.Append(CultureInfo.InvariantCulture, $"if ($wpResults[{after}] -ne '') {{ $wpResults[{index}]='{Skipped}' }} else {{\n");
            script.Append("try {\n& {\n").AppendJoin('\n', now).Append("\n}\n").Append(CultureInfo.InvariantCulture, $"$wpResults[{index}]=''\n");
            script.Append(CultureInfo.InvariantCulture, $"}} catch {{ $wpResults[{index}]=$_.Exception.Message }}\n}}\n");
        }

        script.Append($$"""
            } finally {
            $wpUnloaded=$false
            for ($try = 0; $try -lt 10 -and -not $wpUnloaded; $try++) {
            $Error.Clear(); [GC]::Collect(); [GC]::WaitForPendingFinalizers()
            & $wpReg unload $wpHive | Out-Null
            $wpUnloaded = $LASTEXITCODE -eq 0
            if (-not $wpUnloaded) { Start-Sleep -Milliseconds 500 }
            }
            foreach ($item in $wpResults.Keys) { [Console]::Out.WriteLine("{{Marker}}${item}:" + ($wpResults[$item] -replace '\s+', ' ')) }
            if (-not $wpUnloaded) { [Console]::Out.WriteLine('{{Marker}}{{UnloadStep}}') }
            }
            """);
        return script.ToString();
    }

    private static OperationResult Warning(string message) => new(OperationStatus.PartialSuccess, Message: message);
}
