using System.Text;
using WinProvision.Cli.Parsing;
using WinProvision.Platform.Scheduler;

namespace WinProvision.Cli.Runtime;

/// <summary>Gera o script de <c>winprovision completion powershell</c> a partir das tabelas do parser.</summary>
public static class PowerShellCompletion
{
    public static string Script()
    {
        var words = CliParser.CompletionWords().ToDictionary(StringComparer.Ordinal);
        var tasks = MaintenanceTaskNames.All.Select(MaintenanceTaskNames.Name).ToArray();
        foreach (var action in new[] { "enable", "disable", "status", "run" })
            words[$"schedule {action}"] = tasks;

        var script = new StringBuilder();
        script.AppendLine("Register-ArgumentCompleter -Native -CommandName winprovision, winprovision.exe -ScriptBlock {");
        script.AppendLine("    param($wordToComplete, $commandAst, $cursorPosition)");
        AppendTable(script, "options", CliParser.VerbOptions.ToDictionary(
            pair => pair.Key, pair => pair.Value.Select(option => "--" + option).Append("--help").ToArray()));
        AppendTable(script, "words", words);
        AppendTable(script, "values", CliParser.CompletionValues());
        AppendTable(script, "aliases", CliParser.Aliases.ToDictionary(pair => pair.Key, pair => new[] { pair.Value }));
        script.AppendLine($"    $valueOptions = {List(CliParser.OptionsWithValue.Select(option => "--" + option))}");
        script.Append(Body);
        return script.ToString();
    }

    private const string Body = """
            $done = @($commandAst.CommandElements | Select-Object -Skip 1 |
                Where-Object { $_.Extent.EndOffset -lt $cursorPosition } | ForEach-Object { $_.Extent.Text })

            $positionals = @()
            for ($i = 0; $i -lt $done.Count; $i++) {
                if ($valueOptions -contains $done[$i]) { $i++ }
                elseif (-not $done[$i].StartsWith('-')) { $positionals += $done[$i] }
            }

            $verb = if ($positionals.Count -gt 0) { $positionals[0] } else { '' }
            if ($aliases.ContainsKey($verb)) { $verb = $aliases[$verb][0] }
            $previous = if ($done.Count -gt 0) { $done[-1] } else { '' }

            if ($valueOptions -contains $previous -and $options[$verb] -contains $previous) {
                $key = if ($values.ContainsKey("$verb $previous")) { "$verb $previous" } else { $previous }
                $candidates = @($values[$key])
            }
            elseif ($verb -eq '') {
                $candidates = @($options.Keys | Sort-Object) + @('--help', '--version')
            }
            else {
                $path = (@($verb) + @($positionals | Select-Object -Skip 1)) -join ' '
                $candidates = @($words[$path]) + @($options[$verb])
            }

            $candidates | Where-Object { $_ -and $_.StartsWith($wordToComplete, [System.StringComparison]::OrdinalIgnoreCase) } |
                ForEach-Object { [System.Management.Automation.CompletionResult]::new($_, $_, 'ParameterValue', $_) }
        }

        """;

    private static void AppendTable(StringBuilder script, string name, IReadOnlyDictionary<string, string[]> table)
    {
        script.AppendLine($"    ${name} = @{{");
        foreach (var (key, items) in table.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            script.AppendLine($"        '{key}' = {List(items)}");
        script.AppendLine("    }");
    }

    private static string List(IEnumerable<string> items) => $"@({string.Join(", ", items.Select(item => $"'{item}'"))})";
}
