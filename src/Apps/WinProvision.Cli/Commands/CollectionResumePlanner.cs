using WinProvision.Contracts.Provisioning;

namespace WinProvision.Cli.Commands;

/// <summary>
/// Retomada de <c>winprovision collection apply</c> quando o primeiro logon fica sem internet ou exige reinício.
/// Preserva o comportamento de <c>UnattendFirstLogonResume</c>: checa conectividade via <c>Get-NetConnectionProfile</c>,
/// espera até 5 minutos e faz até 3 tentativas. Ao concluir, remove a pasta e a tarefa; no limite, remove só a tarefa e
/// mantém a cópia e o estado para uma nova tentativa manual.
/// </summary>
internal static class CollectionResumePlanner
{
    public const string TaskName = "WinProvision Collection Resume";
    public const string AttemptsFileName = "attempts.txt";
    public const string GaveUpFileName = "gave-up";
    public const int MaxAttempts = 3;
    public const string DefaultFolder = @"%WINDIR%\Setup\Scripts\" + ProvisioningMediaLayout.CollectionResumeFolderName;
    public const string DefaultFirstRunScript = @"%WINDIR%\Setup\Scripts\" + ProvisioningMediaLayout.FirstRunScriptName;

    internal const string TestOnlineFunction =
        "function Test-WinProvisionOnline { [bool](Get-NetConnectionProfile -ErrorAction SilentlyContinue | Where-Object { $_.IPv4Connectivity -eq 'Internet' -or $_.IPv6Connectivity -eq 'Internet' }) }";

    /// <summary>
    /// Arquivo de trava que a execução original e a retomada usam. Fica ao lado da pasta, que é apagada ao concluir.
    /// </summary>
    public static string LockPath(string resumeFolder) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(System.Environment.ExpandEnvironmentVariables(resumeFolder))) + ".lock";

    public static string BuildResumeScript(
        string executablePath,
        string appFolder,
        bool allowUnsigned,
        string logPath,
        bool requiresInternet = true,
        bool silent = false,
        bool newUsers = false,
        string? lockPath = null,
        bool setupScreen = false)
    {
        var escapedLock = EscapeSingleQuoted(lockPath ?? LockPath(DefaultFolder));
        var escapedExe = EscapeSingleQuoted(executablePath);
        var escapedFolder = EscapeSingleQuoted(appFolder);
        var escapedLog = EscapeSingleQuoted(logPath);
        var unsignedFlag = allowUnsigned ? " --allow-unsigned" : "";
        // A retomada mostra a janela como a execução original, a menos que ela tenha sido silenciosa.
        var silentFlag = silent ? " --silent" : "";
        var newUsersFlag = newUsers ? " --new-users" : "";
        var screenFlag = setupScreen ? " --setup-screen" : "";
        var networkGate = requiresInternet
            ? $$"""
                {{TestOnlineFunction}}
                for ($i = 0; $i -lt 20 -and -not (Test-WinProvisionOnline); $i++) { Start-Sleep -Seconds 15 }
                if (-not (Test-WinProvisionOnline)) { exit }
                """
            : "";

        return $$"""
            $ProgressPreference = 'SilentlyContinue';
            try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false } catch {}
            {{networkGate}}
            # Outra execução em andamento: sai sem gastar tentativa nem apagar a retomada.
            function Test-WinProvisionApplying {
                try { [System.IO.File]::Open('{{escapedLock}}', 'Open', 'Read', 'None').Dispose(); return $false }
                catch [System.IO.FileNotFoundException] { return $false }
                catch [System.IO.DirectoryNotFoundException] { return $false }
                catch [System.UnauthorizedAccessException] {
                    $null = New-Item -ItemType Directory -Force -Path (Split-Path -Parent '{{escapedLog}}') -ErrorAction SilentlyContinue;
                    'A trava do collection apply é de administrador; execute elevado. A retomada saiu sem gastar tentativa.' | Out-File -FilePath '{{escapedLog}}' -Append -Encoding utf8;
                    exit
                }
                catch { return $true }
            }
            function Exit-WinProvisionBusy {
                $null = New-Item -ItemType Directory -Force -Path (Split-Path -Parent '{{escapedLog}}') -ErrorAction SilentlyContinue;
                'Outro collection apply em andamento; a retomada saiu sem gastar tentativa.' | Out-File -FilePath '{{escapedLog}}' -Append -Encoding utf8;
                exit
            }
            if (Test-WinProvisionApplying) { Exit-WinProvisionBusy }
            $folder = Split-Path -Parent $PSCommandPath;
            $attempts = Join-Path $folder '{{AttemptsFileName}}';
            $count = 1 + [int](Get-Content -LiteralPath $attempts -ErrorAction SilentlyContinue);
            # Não dispara mais sozinha; a cópia, o estado, o resultado e este log ficam.
            function Stop-WinProvisionResume {
                Set-Content -LiteralPath (Join-Path $folder '{{GaveUpFileName}}') -Value '{{MaxAttempts}}';
                Remove-Item -LiteralPath $attempts -Force -ErrorAction SilentlyContinue;
                Unregister-ScheduledTask -TaskName '{{TaskName}}' -Confirm:$false -ErrorAction SilentlyContinue;
                $null = New-Item -ItemType Directory -Force -Path (Split-Path -Parent '{{escapedLog}}') -ErrorAction SilentlyContinue;
                'A retomada desistiu após {{MaxAttempts}} tentativas. Para tentar de novo, como administrador: winprovision collection apply "{{escapedFolder}}"' |
                    Out-File -FilePath '{{escapedLog}}' -Append -Encoding utf8;
            }
            # Um item que força reinício não deixa o script chegar ao fim: a contagem vale antes de chamar a CLI.
            if ($count -gt {{MaxAttempts}}) { Stop-WinProvisionResume; exit }
            Set-Content -LiteralPath $attempts -Value $count;
            & {
                "Resuming collection apply (attempt $count).";
                & '{{escapedExe}}' collection apply '{{escapedFolder}}' --yes{{unsignedFlag}}{{newUsersFlag}}{{silentFlag}}{{screenFlag}};
                "winprovision exit code: $LASTEXITCODE";
            } 2>&1 | ForEach-Object { "$_" } | Out-File -FilePath '{{escapedLog}}' -Append -Encoding utf8;
            if ($LASTEXITCODE -notin 0, 4, 3010 -and (Test-WinProvisionApplying)) {
                Set-Content -LiteralPath $attempts -Value ($count - 1);
                Exit-WinProvisionBusy
            }
            if ($LASTEXITCODE -in 0, 4, 3010) {
                Remove-Item -LiteralPath $folder -Recurse -Force -ErrorAction SilentlyContinue;
                Unregister-ScheduledTask -TaskName '{{TaskName}}' -Confirm:$false -ErrorAction SilentlyContinue;
            }
            elseif ($count -ge {{MaxAttempts}}) { Stop-WinProvisionResume }
            """.ReplaceLineEndings("\n");
    }

    /// <param name="scriptPath">O script que a tarefa roda.</param>
    /// <param name="anyAdministrator">Dispara no logon de qualquer administrador, e não só no do usuário atual.</param>
    public static string BuildRegisterCommand(string scriptPath, bool anyAdministrator = false)
    {
        var escapedScript = EscapeSingleQuoted(scriptPath);
        var logon = anyAdministrator ? "New-ScheduledTaskTrigger -AtLogOn" : "New-ScheduledTaskTrigger -AtLogOn -User $user";
        // S-1-5-32-544: o grupo Administradores, qualquer que seja o nome dele no idioma do Windows.
        var principal = anyAdministrator
            ? "New-ScheduledTaskPrincipal -GroupId 'S-1-5-32-544' -RunLevel Highest"
            : "New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Highest";
        return $$"""
            $ErrorActionPreference = 'Stop';
            $user = [Security.Principal.WindowsIdentity]::GetCurrent().Name;
            $connected = Get-CimClass -Namespace 'Root/Microsoft/Windows/TaskScheduler' -ClassName 'MSFT_TaskEventTrigger' | New-CimInstance -ClientOnly -Property @{ Enabled = $true; Subscription = '<QueryList><Query Id="0"><Select Path="Microsoft-Windows-NetworkProfile/Operational">*[System[EventID=10000]]</Select></Query></QueryList>' };
            $null = Register-ScheduledTask -Force -TaskName '{{TaskName}}' `
                -Action (New-ScheduledTaskAction -Execute 'powershell.exe' -Argument '-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File "{{escapedScript}}"') `
                -Trigger @(({{logon}}), $connected) `
                -Principal ({{principal}}) `
                -Settings (New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Hours 6));
            # A retomada assume: a aplicação do primeiro logon não recomeça. Remover a tarefa não encerra a que está rodando.
            Unregister-ScheduledTask -TaskName '{{ProvisioningMediaLayout.FirstRunApplyTaskName}}' -Confirm:$false -ErrorAction SilentlyContinue;
            # Sem a tarefa para remover, o PowerShell 5.1 sairia com 1 e o registro feito pareceria falho.
            exit 0;
            """.ReplaceLineEndings("\n");
    }

    /// <summary>
    /// A tarefa da mídia WinPE que, na inicialização, tira as senhas das cópias do arquivo de resposta e as apaga.
    /// </summary>
    public static string BuildCleanupRegisterCommand(string firstRunScript) => $$"""
        $ErrorActionPreference = 'Stop';
        $null = Register-ScheduledTask -Force -TaskName '{{ProvisioningMediaLayout.AnswerCleanupTaskName}}' `
            -Action (New-ScheduledTaskAction -Execute 'powershell.exe' -Argument '-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File "{{EscapeSingleQuoted(firstRunScript)}}" -Phase Startup') `
            -Trigger (New-ScheduledTaskTrigger -AtStartup) `
            -Principal (New-ScheduledTaskPrincipal -UserId 'S-1-5-18' -LogonType ServiceAccount -RunLevel Highest) `
            -Settings (New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries);
        """.ReplaceLineEndings("\n");

    public static string BuildUnregisterCommand() =>
        $"Unregister-ScheduledTask -TaskName '{TaskName}' -Confirm:$false -ErrorAction SilentlyContinue;";

    public static string ArgumentsForLeastPrivilege(string appFolder, bool allowUnsigned, string? childResultPath = null) =>
        $"collection apply \"{Path.TrimEndingDirectorySeparator(appFolder)}\" --yes --relaunched"
        + (allowUnsigned ? " --allow-unsigned" : "")
        + (string.IsNullOrWhiteSpace(childResultPath) ? "" : $" --child-result \"{childResultPath}\"");

    private static string EscapeSingleQuoted(string value) => value.Replace("'", "''", StringComparison.Ordinal);
}
