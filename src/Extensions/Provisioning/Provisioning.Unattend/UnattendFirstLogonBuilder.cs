using System.Text.RegularExpressions;
using WinProvision.Contracts.Provisioning;

namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Trecho de FirstLogon que entrega a máquina recém-instalada ao módulo App.</summary>
public static partial class UnattendFirstLogonBuilder
{
    public const string Marker = ProvisioningMediaLayout.AnswerFileScriptMarker;

    public const string LogPath = @"C:\ProgramData\WinProvision\Logs\unattend-first-logon.log";

    /// <summary>
    /// Procura a pasta <c>WinProvision\App\</c> no disco do sistema e nas demais unidades, instala o MSI se preciso e roda
    /// <c>winprovision collection apply</c>. O que há na pasta e a retomada são do App; sem a pasta, não faz nada.
    /// O log sai em UTF-8: a saída do WinProvision é lida como UTF-8 e cada linha do stderr vira texto simples
    /// (sem o <c>NativeCommandError</c> do PowerShell 5.1).
    /// </summary>
    public static string BuildWinProvisionSnippet() => $$"""
        {{Marker}}
        Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force;
        $log = '{{LogPath}}';
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $log) | Out-Null;
        $ProgressPreference = 'SilentlyContinue';
        try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false } catch {}
        & {
            $folder = @("$env:SystemDrive\") + @(Get-PSDrive -PSProvider FileSystem | ForEach-Object { $_.Root }) |
                ForEach-Object { Join-Path $_ '{{ProvisioningMediaLayout.AppRelativeFolder}}' } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1;
            if (-not $folder) { 'No {{ProvisioningMediaLayout.AppRelativeFolder}} folder: nothing to apply.'; return }
            $installed = Join-Path "$env:ProgramFiles\WinProvision Store" 'winprovision.exe';
            if (-not (Test-Path -LiteralPath $installed)) {
                $msi = Get-ChildItem -LiteralPath $folder -Filter 'WinProvision.Store-*.msi' -File -ErrorAction SilentlyContinue | Select-Object -First 1;
                if ($msi) {
                    $p = Start-Process msiexec.exe -Wait -PassThru -ArgumentList @('/i', "`"$($msi.FullName)`"", '/qn');
                    "msi exit code: $($p.ExitCode)";
                }
            }
            $exe = @($installed, (Join-Path $folder 'winprovision.exe')) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1;
            if (-not $exe) { 'WinProvision was not found on this computer or in the folder.'; return }
            & $exe collection apply $folder --yes;
            "winprovision exit code: $LASTEXITCODE";
        } 2>&1 | ForEach-Object { "$_" } | Out-File -FilePath $log -Append -Encoding utf8;
        """.ReplaceLineEndings("\n");

    /// <summary>
    /// Acrescenta o trecho ao script de FirstLogon sem duplicá-lo. Um trecho gerado antes, que aplicava um perfil
    /// (<c>winprovision apply</c>), é trocado.
    /// </summary>
    public static UnattendPlan InsertWinProvision(UnattendPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var snippet = BuildWinProvisionSnippet();
        var scripts = plan.AppsAndScripts.Scripts.ToList();
        var index = scripts.FindIndex(s => s.Stage == UnattendScriptStage.FirstLogon && s.Type == UnattendScriptType.Ps1);
        if (index < 0)
            scripts.Add(new(UnattendScriptStage.FirstLogon, UnattendScriptType.Ps1, snippet));
        else if (!scripts[index].Content.Contains(Marker, StringComparison.Ordinal))
            scripts[index] = scripts[index] with { Content = $"{scripts[index].Content.TrimEnd()}\n\n{snippet}".TrimStart() };
        else
            scripts[index] = scripts[index] with
            {
                Content = GeneratedBlock().Replace(scripts[index].Content.ReplaceLineEndings("\n"),
                    old => old.Value.Contains("& $exe apply ", StringComparison.Ordinal) ? snippet : old.Value),
            };

        return plan with { AppsAndScripts = plan.AppsAndScripts with { Scripts = scripts } };
    }

    [GeneratedRegex(@"# WinProvision zero-touch\n.*?Out-File -FilePath \$log[^\n]*;", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex GeneratedBlock();
}
