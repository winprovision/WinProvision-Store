namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Trecho de FirstLogon que entrega a máquina recém-instalada ao WinProvision (zero-touch).</summary>
public static class UnattendFirstLogonBuilder
{
    public const string Marker = "# WinProvision zero-touch";

    public const string LogPath = @"C:\ProgramData\WinProvision\Logs\unattend-first-logon.log";

    /// <summary>
    /// Procura <c>winprovision.exe</c> na instalação padrão ou na pasta <c>WinProvision\</c> de qualquer unidade
    /// (pendrive/ISO). Com um <c>winprovision-profile.json</c> ao lado aplica o perfil; sem ele prepara os motores.
    /// A receita usa a fase <c>interactive</c>: o FirstLogonCommands roda elevado, então ajustes de máquina e pacotes
    /// sem escopo <c>User</c> também valem. <c>first-logon</c> serve só à retomada do que o SetupComplete adiou.
    /// </summary>
    /// <param name="profileSource">
    /// Perfil declarativo a aplicar com <c>winprovision apply</c>: caminho (relativo à pasta do executável ou absoluto)
    /// ou fonte de perfil configurada. Nulo mantém a detecção automática do <c>winprovision-profile.json</c> e do MSI
    /// <c>WinProvision.Store-*.msi</c>.
    /// </param>
    public static string BuildWinProvisionSnippet(string? profileSource = null)
    {
        var apply = profileSource is null
            ? """
              $recipe = $roots | ForEach-Object { Join-Path $_ 'winprovision-profile.json' } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1;
                  if ($recipe) {
                      if ((Get-Content -LiteralPath $recipe -Raw) -match '"(tweaks|appxCleanup|office)"\s*:') { & $exe apply $recipe --phase interactive --continue-on-error }
                      else { & $exe apply $recipe }
                  }
                  else { & $exe bootstrap }
              """
            : $"& $exe apply {SourceArgument(profileSource)}";
        return $$"""
        {{Marker}}
        Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force;
        $log = '{{LogPath}}';
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $log) | Out-Null;
        & {
            $roots = @("$env:ProgramFiles\WinProvision Store") + @(Get-PSDrive -PSProvider FileSystem | ForEach-Object { Join-Path $_.Root 'WinProvision' });
            $installed = Join-Path "$env:ProgramFiles\WinProvision Store" 'winprovision.exe';
            if (-not (Test-Path -LiteralPath $installed)) {
                $msi = $roots | Where-Object { Test-Path -LiteralPath $_ } | ForEach-Object { Get-ChildItem -LiteralPath $_ -Filter 'WinProvision.Store-*.msi' -File -ErrorAction SilentlyContinue } | Select-Object -First 1;
                if ($msi) {
                    $p = Start-Process msiexec.exe -Wait -PassThru -ArgumentList @('/i', "`"$($msi.FullName)`"", '/qn');
                    "msi exit code: $($p.ExitCode)";
                }
            }
            $exe = $roots | ForEach-Object { Join-Path $_ 'winprovision.exe' } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1;
            if (-not $exe) { 'WinProvision was not found on this computer or on any drive.'; return }
            {{apply}}
            "winprovision exit code: $LASTEXITCODE";
        } *>&1 | Tee-Object -FilePath $log -Append;
        """.ReplaceLineEndings("\n");
    }

    /// <summary>Literal PowerShell entre aspas simples; as aspas tipográficas também fecham a string no PowerShell.</summary>
    private static string SourceArgument(string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        if (source.Any(char.IsControl))
            throw new ArgumentException("A fonte do perfil não pode ter quebras de linha.", nameof(source));

        var escaped = source;
        foreach (var quote in (ReadOnlySpan<char>)['\'', '\u2018', '\u2019', '\u201A', '\u201B'])
            escaped = escaped.Replace($"{quote}", $"{quote}{quote}", StringComparison.Ordinal);

        var isAbsolute = Path.IsPathRooted(source) || source.Contains(':', StringComparison.Ordinal);
        return isAbsolute ? $"'{escaped}'" : $"(Join-Path (Split-Path -Parent $exe) '{escaped}')";
    }

    /// <summary>Acrescenta o trecho ao script de FirstLogon sem duplicá-lo.</summary>
    public static UnattendPlan InsertWinProvision(UnattendPlan plan, string? profileSource = null)
    {
        var scripts = plan.AppsAndScripts.Scripts.ToList();
        var index = scripts.FindIndex(s => s.Stage == UnattendScriptStage.FirstLogon && s.Type == UnattendScriptType.Ps1);
        if (index < 0)
            scripts.Add(new(UnattendScriptStage.FirstLogon, UnattendScriptType.Ps1, BuildWinProvisionSnippet(profileSource)));
        else if (!scripts[index].Content.Contains(Marker, StringComparison.Ordinal))
            scripts[index] = scripts[index] with { Content = $"{scripts[index].Content.TrimEnd()}\n\n{BuildWinProvisionSnippet(profileSource)}".TrimStart() };

        return plan with { AppsAndScripts = plan.AppsAndScripts with { Scripts = scripts } };
    }
}
