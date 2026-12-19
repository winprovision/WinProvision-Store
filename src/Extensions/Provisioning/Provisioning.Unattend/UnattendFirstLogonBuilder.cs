namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Trecho de FirstLogon que entrega a máquina recém-instalada ao WinProvision (zero-touch).</summary>
public static class UnattendFirstLogonBuilder
{
    public const string Marker = "# WinProvision zero-touch";

    public const string LogPath = @"C:\ProgramData\WinProvision\Logs\unattend-first-logon.log";

    /// <summary>
    /// Procura <c>winprovision.exe</c> na instalação padrão ou na pasta <c>WinProvision\</c> de qualquer unidade
    /// (pendrive/ISO). Com um <c>winprovision-profile.json</c> ao lado aplica o perfil; sem ele prepara os motores.
    /// </summary>
    public static string BuildWinProvisionSnippet() => $$"""
        {{Marker}}
        Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force;
        $log = '{{LogPath}}';
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $log) | Out-Null;
        & {
            $roots = @("$env:ProgramFiles\WinProvision Store") + @(Get-PSDrive -PSProvider FileSystem | ForEach-Object { Join-Path $_.Root 'WinProvision' });
            $exe = $roots | ForEach-Object { Join-Path $_ 'winprovision.exe' } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1;
            if (-not $exe) { 'WinProvision was not found on this computer or on any drive.'; return }
            $recipe = Join-Path (Split-Path -Parent $exe) 'winprovision-profile.json';
            if (Test-Path -LiteralPath $recipe) { & $exe apply $recipe --phase first-logon --continue-on-error }
            else { & $exe bootstrap }
            "winprovision exit code: $LASTEXITCODE";
        } *>&1 | Tee-Object -FilePath $log -Append;
        """.ReplaceLineEndings("\n");

    /// <summary>Acrescenta o trecho ao script de FirstLogon sem duplicá-lo.</summary>
    public static UnattendPlan InsertWinProvision(UnattendPlan plan)
    {
        var scripts = plan.AppsAndScripts.Scripts.ToList();
        var index = scripts.FindIndex(s => s.Stage == UnattendScriptStage.FirstLogon && s.Type == UnattendScriptType.Ps1);
        if (index < 0)
            scripts.Add(new(UnattendScriptStage.FirstLogon, UnattendScriptType.Ps1, BuildWinProvisionSnippet()));
        else if (!scripts[index].Content.Contains(Marker, StringComparison.Ordinal))
            scripts[index] = scripts[index] with { Content = $"{scripts[index].Content.TrimEnd()}\n\n{BuildWinProvisionSnippet()}".TrimStart() };

        return plan with { AppsAndScripts = plan.AppsAndScripts with { Scripts = scripts } };
    }
}
