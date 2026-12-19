// Adaptado de PowerShellSequence (unattend-generator, Main.cs). Copyright (c) 2024-2026 Christoph Schneegans. MIT License.
using System.Text;

namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Comandos PowerShell executados em sequência, num estágio, com log próprio.</summary>
internal sealed class UnattendScriptSequence(string fileName, string activity, string logFile)
{
    private readonly List<string> commands = [];

    public string FileName { get; } = fileName;
    public bool RestartExplorer { get; set; }
    public bool IsEmpty => commands.Count == 0 && !RestartExplorer;

    public void Add(string command) => commands.Add(command.ReplaceLineEndings("\n").TrimEnd('\n'));

    public void InvokeFile(string path) => Add($"& '{path}';");

    public string Build()
    {
        var s = new StringBuilder("$scripts = @(\n");
        // Sem recuo dentro do bloco: um here-string exige o terminador na coluna zero.
        void Block(string command) => s.Append("\t{\n").Append(command).Append("\n\t};\n");

        commands.ForEach(Block);
        if (RestartExplorer)
        {
            Block("Get-Process -Name 'explorer' -ErrorAction 'SilentlyContinue' | Where-Object -FilterScript { $_.SessionId -eq ( Get-Process -Id $PID ).SessionId; } | Stop-Process -Force;");
        }

        s.Append(");\n\n");
        s.Append($$"""
            & {
              [float] $complete = 0;
              [float] $increment = 100 / $scripts.Count;
              foreach( $script in $scripts ) {
                Write-Progress -Id 0 -Activity "{{activity}} Do not close this window." -PercentComplete $complete;
                $start = [datetime]::Now;
                & $script;
                '*** Finished command after {0:0} ms.' -f [datetime]::Now.Subtract( $start ).TotalMilliseconds;
                $complete += $increment;
              }
            } *>&1 | Out-String -Width 1KB -Stream >> "{{logFile}}";
            """.ReplaceLineEndings("\n"));
        return s.ToString();
    }
}
