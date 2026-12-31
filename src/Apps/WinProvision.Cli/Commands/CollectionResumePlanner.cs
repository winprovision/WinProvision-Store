namespace WinProvision.Cli.Commands;

/// <summary>
/// Retomada de <c>winprovision collection apply</c> quando o primeiro logon fica sem internet ou exige reinício.
/// Preserva o comportamento de <c>UnattendFirstLogonResume</c>: checa conectividade via <c>Get-NetConnectionProfile</c>,
/// espera até 5 minutos, faz até 3 tentativas e remove a pasta/tarefa ao concluir ou atingir o limite.
/// </summary>
internal static class CollectionResumePlanner
{
    public const string TaskName = "WinProvision Collection Resume";
    public const string AttemptsFileName = "attempts.txt";
    public const int MaxAttempts = 3;
    public const string DefaultFolder = @"%WINDIR%\Setup\Scripts\WinProvisionCollectionResume";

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
        string? lockPath = null)
    {
        var escapedLock = EscapeSingleQuoted(lockPath ?? LockPath(DefaultFolder));
        var escapedExe = EscapeSingleQuoted(executablePath);
        var escapedFolder = EscapeSingleQuoted(appFolder);
        var escapedLog = EscapeSingleQuoted(logPath);
        var unsignedFlag = allowUnsigned ? " --allow-unsigned" : "";
        // A retomada mostra a janela como a execução original, a menos que ela tenha sido silenciosa.
        var silentFlag = silent ? " --silent" : "";
        var newUsersFlag = newUsers ? " --new-users" : "";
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
            Set-Content -LiteralPath $attempts -Value $count;
            & {
                "Resuming collection apply (attempt $count).";
                & '{{escapedExe}}' collection apply '{{escapedFolder}}' --yes{{unsignedFlag}}{{newUsersFlag}}{{silentFlag}};
                "winprovision exit code: $LASTEXITCODE";
            } 2>&1 | ForEach-Object { "$_" } | Out-File -FilePath '{{escapedLog}}' -Append -Encoding utf8;
            if ($LASTEXITCODE -notin 0, 4, 3010 -and (Test-WinProvisionApplying)) {
                Set-Content -LiteralPath $attempts -Value ($count - 1);
                Exit-WinProvisionBusy
            }
            if ($LASTEXITCODE -in 0, 4, 3010 -or $count -ge {{MaxAttempts}}) {
                Remove-Item -LiteralPath $folder -Recurse -Force -ErrorAction SilentlyContinue;
                Unregister-ScheduledTask -TaskName '{{TaskName}}' -Confirm:$false -ErrorAction SilentlyContinue;
            }
            """.ReplaceLineEndings("\n");
    }

    public static string BuildRegisterCommand(string scriptPath)
    {
        var escapedScript = EscapeSingleQuoted(scriptPath);
        return $$"""
            $user = [Security.Principal.WindowsIdentity]::GetCurrent().Name;
            $connected = Get-CimClass -Namespace 'Root/Microsoft/Windows/TaskScheduler' -ClassName 'MSFT_TaskEventTrigger' | New-CimInstance -ClientOnly -Property @{ Enabled = $true; Subscription = '<QueryList><Query Id="0"><Select Path="Microsoft-Windows-NetworkProfile/Operational">*[System[EventID=10000]]</Select></Query></QueryList>' };
            $null = Register-ScheduledTask -Force -TaskName '{{TaskName}}' `
                -Action (New-ScheduledTaskAction -Execute 'powershell.exe' -Argument '-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File "{{escapedScript}}"') `
                -Trigger @((New-ScheduledTaskTrigger -AtLogOn -User $user), $connected) `
                -Principal (New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Highest) `
                -Settings (New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Hours 6));
            """.ReplaceLineEndings("\n");
    }

    public static string BuildUnregisterCommand() =>
        $"Unregister-ScheduledTask -TaskName '{TaskName}' -Confirm:$false -ErrorAction SilentlyContinue;";

    public static string ArgumentsForLeastPrivilege(string appFolder, bool allowUnsigned, string? childResultPath = null) =>
        $"collection apply \"{Path.TrimEndingDirectorySeparator(appFolder)}\" --yes --relaunched"
        + (allowUnsigned ? " --allow-unsigned" : "")
        + (string.IsNullOrWhiteSpace(childResultPath) ? "" : $" --child-result \"{childResultPath}\"");

    private static string EscapeSingleQuoted(string value) => value.Replace("'", "''", StringComparison.Ordinal);
}
