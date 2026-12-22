// Estrutura e comandos adaptados de unattend-generator (modifier/*.cs).
// Copyright (c) 2024-2026 Christoph Schneegans. MIT License.
using static WinProvision.Providers.Provisioning.Unattend.UnattendXmlBuilder;

namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Scripts do usuário, AppLocker e o extrator dos arquivos embutidos.</summary>
internal static class UnattendScriptsBuilder
{
    internal static void AddSteps(UnattendBuildContext c)
    {
        var apps = c.Plan.AppsAndScripts;
        if (apps.RestartExplorer)
            c.UserOnce.RestartExplorer = true;

        if (apps.AppLockerPolicyXml.Trim().Length > 0)
        {
            var path = c.Embed("AppLockerPolicy.xml", ParseXml(apps.AppLockerPolicyXml).ToString());
            c.System.Add($"""
                Get-Service -Name 'AppIDSvc' | Set-Service -StartupType 'Automatic';
                Get-Service -Name 'AppIDSvc' | Start-Service;
                Set-AppLockerPolicy -XmlPolicy '{path}';
                """);
        }

        var index = 0;
        foreach (var script in apps.Scripts)
        {
            var extension = script.Type == UnattendScriptType.Ps1 ? "ps1" : "cmd";
            var path = c.Embed(Invariant($"unattend-{++index:x2}.{extension}"), script.Content);
            var sequence = script.Stage switch
            {
                UnattendScriptStage.System => c.System,
                UnattendScriptStage.DefaultUser => c.DefaultUser,
                UnattendScriptStage.FirstLogon => c.FirstLogon,
                _ => c.UserOnce,
            };
            if (script.Type == UnattendScriptType.Ps1)
                sequence.InvokeFile(path);
            else
                sequence.Add(path + ";");
        }
    }

    // Extrai os arquivos embutidos; .cmd precisa de CRLF, que o parser XML normaliza para LF.
    internal const string ExtractScript = """
        param( [xml] $Document );
        foreach( $file in $Document.unattend.Extensions.File ) {
            $path = [System.Environment]::ExpandEnvironmentVariables( $file.GetAttribute( 'path' ) );
            $null = New-Item -ItemType 'Directory' -Force -Path ( Split-Path -Path $path -Parent );
            $encoding = switch( [System.IO.Path]::GetExtension( $path ) ) {
                { $_ -in '.ps1', '.xml' } { [System.Text.UTF8Encoding]::new( $true ); }
                { $_ -in '.reg', '.js' } { [System.Text.UnicodeEncoding]::new( $false, $true ); }
                default { [System.Text.Encoding]::Default; }
            };
            $text = $file.InnerText.Trim() -replace '\r?\n', "`r`n";
            $bytes = $encoding.GetPreamble() + $encoding.GetBytes( $text );
            [System.IO.File]::WriteAllBytes( $path, $bytes );
        }
        """;
}
