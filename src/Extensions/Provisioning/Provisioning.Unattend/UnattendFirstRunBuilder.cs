using System.Text;
using WinProvision.Contracts.WinPe;

namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>
/// Scripts que instalam o WinProvision no Windows aplicado pelo WinPE. Rodam a partir de <c>C:\WinProvision\FirstRun</c>:
/// o do <c>SetupComplete</c> instala o MSI e os itens de máquina do pacote offline; o do primeiro logon faz o que ele não
/// fez (o Windows o ignora com chave OEM), instala os itens do usuário e aplica o perfil, que precisa da sessão da pessoa.
/// </summary>
public static class UnattendFirstRunBuilder
{
    public const string LogPath = @"C:\ProgramData\WinProvision\Logs\first-run.log";

    // O mesmo valor que `offline install --phase setup-complete` grava para os itens por usuário.
    private const string OfflineRunOnce = "WinProvisionOfflineFirstLogon";

    public static string BuildSetupComplete(bool allowUnsigned = false) =>
        (Common(allowUnsigned) + """
            & {
                'SetupComplete';
                Install-WinProvision;
                Install-OfflineMachine;
            } 2>&1 | ForEach-Object { "$_" } | Out-File -FilePath $log -Append -Encoding utf8;
            try { $mutex.ReleaseMutex() } catch {}

            """).ReplaceLineEndings("\n");

    public static string BuildFirstLogon(bool allowUnsigned = false) =>
        ($$"""
            param([switch]$SkipProfile)

            """ + Common(allowUnsigned) + $$"""
            & {
                'FirstLogon';
                Install-WinProvision;
                Install-OfflineMachine;
                if ((Test-Path -LiteralPath $offline) -and (Test-Path -LiteralPath $exe)) {
                    Remove-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce' -Name '{{OfflineRunOnce}}' -ErrorAction SilentlyContinue;
                    & $exe offline install $offline --yes --phase first-logon{{Unsigned(allowUnsigned)}};
                    "offline package (user) exit code: $LASTEXITCODE";
                }
            } 2>&1 | ForEach-Object { "$_" } | Out-File -FilePath $log -Append -Encoding utf8;
            try { $mutex.ReleaseMutex() } catch {}
            if (-not $SkipProfile -and (Test-Path -LiteralPath (Join-Path $media '{{UnattendMediaBundleBuilder.ProfileFileName}}'))) {

            """ + UnattendFirstLogonBuilder.BuildWinProvisionSnippet() + "\n}\n").ReplaceLineEndings("\n");

    /// <summary>UTF-8 com BOM: sem ele o PowerShell 5.1 lê o arquivo na página ANSI.</summary>
    public static byte[] Encode(string script) => [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(script)];

    private static string Unsigned(bool allow) => allow ? " --allow-unsigned" : "";

    private static string Common(bool allowUnsigned) => $$"""
        $ProgressPreference = 'SilentlyContinue';
        try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false } catch {}
        $media = Split-Path -Parent $PSScriptRoot;
        $exe = "$env:ProgramFiles\WinProvision Store\winprovision.exe";
        $offline = Join-Path $media '{{WinPeFirstRun.OfflinePackageFileName}}';
        $offlineDone = Join-Path $PSScriptRoot 'offline.done';
        $log = '{{LogPath}}';
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $log) | Out-Null;
        $mutex = New-Object System.Threading.Mutex $false, 'Global\WinProvisionFirstRun';
        try { $null = $mutex.WaitOne([TimeSpan]::FromHours(1)) } catch {}
        function Install-WinProvision {
            if (Test-Path -LiteralPath $exe) { return }
            $msi = Get-ChildItem -LiteralPath $media -Filter 'WinProvision.Store-*.msi' -File -ErrorAction SilentlyContinue | Select-Object -First 1;
            if (-not $msi) { "WinProvision installer not found in $media."; return }
            foreach ($attempt in 1..10) {
                $p = Start-Process msiexec.exe -Wait -PassThru -ArgumentList @('/i', "`"$($msi.FullName)`"", '/qn', '/norestart');
                "msi exit code: $($p.ExitCode)";
                if ($p.ExitCode -ne 1618) { break }
                Start-Sleep -Seconds 30;
            }
        }
        function Install-OfflineMachine {
            if (-not (Test-Path -LiteralPath $offline) -or (Test-Path -LiteralPath $offlineDone) -or -not (Test-Path -LiteralPath $exe)) { return }
            & $exe offline install $offline --yes --phase setup-complete{{Unsigned(allowUnsigned)}};
            "offline package (machine) exit code: $LASTEXITCODE";
            if ($LASTEXITCODE -in 0, 3010) { New-Item -ItemType File -Force -Path $offlineDone | Out-Null }
        }

        """;
}
