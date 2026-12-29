namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>
/// Retomada dos programas quando o primeiro logon ficou sem internet: uma tarefa agendada reaplica só a seção
/// <c>software</c> do perfil quando a rede conecta ou no próximo logon. O que já foi instalado é pulado pelo registro do CLI.
/// </summary>
internal static class UnattendFirstLogonResume
{
    public const string TaskName = "WinProvision Resume";

    /// <summary>Só administradores gravam aqui; a tarefa roda elevada, então o script não pode ficar em <c>ProgramData</c>.</summary>
    private const string Folder = @"$env:windir\Setup\Scripts\WinProvisionResume";

    private const string TestOnline = """
        function Test-WinProvisionOnline { [bool](Get-NetConnectionProfile -ErrorAction SilentlyContinue | Where-Object { $_.IPv4Connectivity -eq 'Internet' -or $_.IPv6Connectivity -eq 'Internet' }) }
        """;

    /// <summary>Roda antes de aplicar o perfil.</summary>
    public static string Before { get; } = $"    {TestOnline}\n    $online = Test-WinProvisionOnline;\n";

    /// <summary>
    /// Roda depois. Só agenda se algo falhou e faltou internet antes ou depois. Sem o WinProvision instalado, copia o app
    /// da mídia para a pasta da retomada: a tarefa elevada nunca roda um executável do pendrive.
    /// </summary>
    public static string After { get; } = ($$"""
            $source = if ($embedded) { Join-Path $embedded 'winprovision-profile.json' } else { $recipe };
            if ($LASTEXITCODE -notin 0, 3010 -and -not ($online -and (Test-WinProvisionOnline)) -and ((Test-Path -LiteralPath $installed) -or $exe) -and $source -and (Test-Path -LiteralPath $source)) {
                $pending = Get-Content -LiteralPath $source -Raw -Encoding UTF8 | ConvertFrom-Json;
                if ($pending.schemaVersion -eq 2 -and ($pending.software.packages -or $pending.software.office)) {
                    $folder = "{{Folder}}";
                    $null = New-Item -ItemType Directory -Force -Path $folder;
                    if (-not (Test-Path -LiteralPath $installed)) {
                        Copy-Item -LiteralPath (Split-Path -Parent $exe) -Destination "$folder\app" -Recurse -Force;
                    }
                    $pending.PSObject.Properties.Remove('appearance');
                    $pending.PSObject.Properties.Remove('system');
                    [IO.File]::WriteAllText("$folder\winprovision-profile.json", (ConvertTo-Json $pending -Depth 20));
                    $office = $pending.software.office.configurationFile.relativePath;
                    if ($office) {
                        $null = New-Item -ItemType Directory -Force -Path (Split-Path -Parent (Join-Path $folder $office));
                        Copy-Item -LiteralPath (Join-Path (Split-Path -Parent $source) $office) -Destination (Join-Path $folder $office) -Force;
                    }
                    [IO.File]::WriteAllText("$folder\resume.ps1", @'

        """ + ResumeScript + "\n" + $$"""
        '@);
                    $user = [Security.Principal.WindowsIdentity]::GetCurrent().Name;
                    $connected = Get-CimClass -Namespace 'Root/Microsoft/Windows/TaskScheduler' -ClassName 'MSFT_TaskEventTrigger' | New-CimInstance -ClientOnly -Property @{ Enabled = $true; Subscription = '<QueryList><Query Id="0"><Select Path="Microsoft-Windows-NetworkProfile/Operational">*[System[EventID=10000]]</Select></Query></QueryList>' };
                    $null = Register-ScheduledTask -Force -TaskName '{{TaskName}}' `
                        -Action (New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$folder\resume.ps1`"") `
                        -Trigger @((New-ScheduledTaskTrigger -AtLogOn -User $user), $connected) `
                        -Principal (New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Highest) `
                        -Settings (New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Hours 6));
                    'No internet connection: the programs will be installed when the network is available.';
                }
            }

        """).ReplaceLineEndings("\n");

    /// <summary>O script da tarefa. Fica num here-string de aspas simples: nenhuma linha pode começar com <c>'@</c>.</summary>
    internal static string ResumeScript => $$"""
        $ProgressPreference = 'SilentlyContinue';
        try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false } catch {}
        {{TestOnline}}
        for ($i = 0; $i -lt 20 -and -not (Test-WinProvisionOnline); $i++) { Start-Sleep -Seconds 15 }
        if (-not (Test-WinProvisionOnline)) { exit }
        $folder = Split-Path -Parent $PSCommandPath;
        $attempts = "$folder\attempts.txt";
        $count = 1 + [int](Get-Content -LiteralPath $attempts -ErrorAction SilentlyContinue);
        Set-Content -LiteralPath $attempts -Value $count;
        & {
            "Resuming the programs (attempt $count).";
            $exe = "$env:ProgramFiles\WinProvision Store\winprovision.exe";
            if (-not (Test-Path -LiteralPath $exe)) { $exe = "$folder\app\winprovision.exe" }
            & $exe apply "$folder\winprovision-profile.json";
            "winprovision exit code: $LASTEXITCODE";
        } 2>&1 | ForEach-Object { "$_" } | Out-File -FilePath '{{UnattendFirstLogonBuilder.LogPath}}' -Append -Encoding utf8;
        if ($LASTEXITCODE -in 0, 3010 -or $count -ge 3) {
            Remove-Item -LiteralPath $folder -Recurse -Force;
            Unregister-ScheduledTask -TaskName '{{TaskName}}' -Confirm:$false;
        }
        """.ReplaceLineEndings("\n");
}
