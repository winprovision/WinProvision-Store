using System.Text.RegularExpressions;
using WinProvision.Contracts.WinPe;

namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Arquivo levado dentro do script de FirstLogon; o caminho é relativo à pasta do perfil.</summary>
public sealed record UnattendEmbeddedFile(string RelativePath, byte[] Content);

/// <summary>Trecho de FirstLogon que entrega a máquina recém-instalada ao WinProvision (zero-touch).</summary>
public static class UnattendFirstLogonBuilder
{
    public const string Marker = WinPeFirstRun.AnswerFileMarker;

    public const string LogPath = @"C:\ProgramData\WinProvision\Logs\unattend-first-logon.log";

    /// <summary>
    /// Procura <c>winprovision.exe</c> na instalação padrão ou na pasta <c>WinProvision\</c> de qualquer unidade
    /// (pendrive/ISO), instala o MSI se preciso e entrega o perfil a <c>winprovision apply</c>, sem escolher fase nem formato:
    /// o CLI decide pelo <c>schemaVersion</c> do arquivo. Sem perfil, só prepara os motores (<c>bootstrap</c>).
    /// O log sai em UTF-8: a saída do WinProvision é lida como UTF-8 e cada linha do stderr vira texto simples
    /// (sem o <c>NativeCommandError</c> do PowerShell 5.1).
    /// </summary>
    /// <param name="profileSource">
    /// Perfil a aplicar com <c>winprovision apply</c>: caminho (relativo à pasta do executável ou absoluto)
    /// ou fonte de perfil configurada. Nulo mantém a detecção automática do <c>winprovision-profile.json</c> e do MSI
    /// <c>WinProvision.Store-*.msi</c>.
    /// </param>
    public static string BuildWinProvisionSnippet(string? profileSource = null)
    {
        var apply = profileSource is null
            ? """
              $recipe = $roots | ForEach-Object { Join-Path $_ 'winprovision-profile.json' } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1;
                  if ($recipe) { & $exe apply $recipe } else { & $exe bootstrap }
              """
            : $"& $exe apply {SourceArgument(profileSource)}";
        return Compose("", apply);
    }

    /// <summary>
    /// Como <see cref="BuildWinProvisionSnippet"/>, com o perfil dentro do próprio script: depois de formatar, nenhum caminho
    /// do computador que gerou o arquivo existe. Os arquivos são gravados em <c>%ProgramData%\WinProvision\Profile</c>.
    /// </summary>
    /// <param name="files">O primeiro é o perfil; os demais são os arquivos que ele cita.</param>
    public static string BuildEmbeddedSnippet(IReadOnlyList<UnattendEmbeddedFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (files.Count == 0)
            throw new ArgumentException("At least one file is required.", nameof(files));

        var block = EmbeddedFolderLine + string.Concat(files.Select(file =>
            $"    $file = Join-Path $embedded {RelativeLiteral(file.RelativePath)}; "
            + "$null = New-Item -ItemType Directory -Force -Path (Split-Path -Parent $file); "
            + $"[IO.File]::WriteAllBytes($file, [Convert]::FromBase64String('{Convert.ToBase64String(file.Content)}'));\n"));
        return Compose(block, $"& $exe apply (Join-Path $embedded {RelativeLiteral(files[0].RelativePath)})");
    }

    private const string EmbeddedFolderLine = "    $embedded = \"$env:ProgramData\\WinProvision\\Profile\";\n";

    private static string RelativeLiteral(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) || path.Any(char.IsControl)
            || path.Contains(':', StringComparison.Ordinal) || path.Split('/', '\\').Contains(".."))
            throw new ArgumentException($"Unsafe path: '{path}'.", nameof(path));
        return $"'{Escape(path)}'";
    }

    private static string Compose(string embedded, string apply) =>
        Compose(embedded, apply, UnattendFirstLogonResume.Before, UnattendFirstLogonResume.After);

    private static string Compose(string embedded, string apply, string before, string after)
    {
        return $$"""
        {{Marker}}
        Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force;
        $log = '{{LogPath}}';
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $log) | Out-Null;
        $ProgressPreference = 'SilentlyContinue';
        try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false } catch {}
        & {
        {{embedded}}    $roots = @("$env:ProgramFiles\WinProvision Store") + @(Get-PSDrive -PSProvider FileSystem | ForEach-Object { Join-Path $_.Root 'WinProvision' });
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
        {{before}}    {{apply}}
            "winprovision exit code: $LASTEXITCODE";
        {{after}}} 2>&1 | ForEach-Object { "$_" } | Out-File -FilePath $log -Append -Encoding utf8;
        """.ReplaceLineEndings("\n");
    }

    /// <summary>Literal PowerShell entre aspas simples; as aspas tipográficas também fecham a string no PowerShell.</summary>
    private static string SourceArgument(string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        if (source.Any(char.IsControl))
            throw new ArgumentException("A fonte do perfil não pode ter quebras de linha.", nameof(source));

        var escaped = Escape(source);
        var isAbsolute = Path.IsPathRooted(source) || source.Contains(':', StringComparison.Ordinal);
        return isAbsolute ? $"'{escaped}'" : $"(Join-Path (Split-Path -Parent $exe) '{escaped}')";
    }

    private static string Escape(string value)
    {
        foreach (var quote in (ReadOnlySpan<char>)['\'', '\u2018', '\u2019', '\u201A', '\u201B'])
            value = value.Replace($"{quote}", $"{quote}{quote}", StringComparison.Ordinal);
        return value;
    }

    /// <summary>
    /// Cópia do plano cujo FirstLogon aplica o perfil: embutido em <paramref name="embedded"/> ou, sem ele, o
    /// <c>winprovision-profile.json</c> da mídia. Troca o trecho gerado pelo app (inclusive o de versões antigas, que
    /// apontava para a pasta de perfis do computador de origem); um trecho que a pessoa editou fica como está.
    /// </summary>
    public static UnattendPlan WithProfile(UnattendPlan plan, IReadOnlyList<UnattendEmbeddedFile>? embedded = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var snippet = embedded is null ? BuildWinProvisionSnippet() : BuildEmbeddedSnippet(embedded);
        var found = false;
        var scripts = plan.AppsAndScripts.Scripts.Select(script =>
        {
            if (script.Stage != UnattendScriptStage.FirstLogon || script.Type != UnattendScriptType.Ps1
                || !script.Content.Contains(Marker, StringComparison.Ordinal))
                return script;
            found = true;
            return script with { Content = GeneratedSnippet.Replace(script.Content.ReplaceLineEndings("\n"), _ => snippet) };
        }).ToList();
        if (found)
            return plan with { AppsAndScripts = plan.AppsAndScripts with { Scripts = scripts } };

        var index = scripts.FindIndex(s => s.Stage == UnattendScriptStage.FirstLogon && s.Type == UnattendScriptType.Ps1);
        if (index < 0)
            scripts.Add(new(UnattendScriptStage.FirstLogon, UnattendScriptType.Ps1, snippet));
        else
            scripts[index] = scripts[index] with { Content = $"{scripts[index].Content.TrimEnd()}\n\n{snippet}".TrimStart() };
        return plan with { AppsAndScripts = plan.AppsAndScripts with { Scripts = scripts } };
    }

    private static readonly Regex GeneratedSnippet = CreateSnippetPattern();

    private static Regex CreateSnippetPattern()
    {
        var full = BuildWinProvisionSnippet();
        var start = full.IndexOf("if ($recipe)", StringComparison.Ordinal);
        start = full.LastIndexOf("$recipe = ", start, StringComparison.Ordinal);
        var end = full.IndexOf("    \"winprovision exit code", start, StringComparison.Ordinal);
        var automatic = full[start..end].TrimEnd('\n');
        var pattern = Regex.Escape(Compose("\u0001", "\u0002", "\u0003", "\u0004"))
            .Replace("\u0001", "(?:" + Regex.Escape(EmbeddedFolderLine) + "(?:[^\\n]*FromBase64String[^\\n]*\\n)+)?", StringComparison.Ordinal)
            // Opcionais: arquivos gerados antes da retomada não têm estes trechos.
            .Replace("\u0003", "(?:" + Regex.Escape(UnattendFirstLogonResume.Before) + ")?", StringComparison.Ordinal)
            .Replace("\u0004", "(?:" + Regex.Escape(UnattendFirstLogonResume.After) + ")?", StringComparison.Ordinal)
            .Replace("\u0002", "(?:" + Regex.Escape(automatic)
                + @"|& \$exe apply \(Join-Path \$embedded [^\n]*\)|& \$exe apply '[^\n]*\\ProvisioningProfiles\\[^\n]*')", StringComparison.Ordinal);
        return new Regex(pattern, RegexOptions.CultureInvariant);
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
