// Adaptado de unattend-generator (modifier/Disk.cs, CommandBuilder e EchoProcessor).
// Copyright (c) 2024-2026 Christoph Schneegans. MIT License.
using System.Text;

namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Texto do <c>pe.cmd</c> em montagem, compartilhado pelas etapas.</summary>
internal sealed class UnattendPeScript
{
    private const int Steps = 6;

    private readonly StringBuilder _text = new();
    private int _step;

    public void Line(string text) => _text.Append(text).Append('\n');

    public void Block(string text) => Line(text.ReplaceLineEndings("\n"));

    /// <summary>Abre a próxima etapa numerada, na tela e no log.</summary>
    public void Step(string title) => Line($"call :print \"[{++_step}/{Steps}] {title}\"");

    /// <summary>
    /// Pergunta no PE e volta a <paramref name="retry"/> se a resposta não casar com <paramref name="pattern"/>.
    /// A resposta é conferida num arquivo, sem entrar numa linha de comando: aspas ou <c>&amp;</c> digitados não
    /// são executados nem derrubam o script.
    /// </summary>
    public void Ask(string variable, string prompt, string pattern, string retry, bool ignoreCase = false)
    {
        const string answer = @"X:\answer.txt";
        Line($"set \"{variable}=\"");
        Line($"set /p \"{variable}={prompt}\" || goto {retry}");
        Line($"set {variable}>{answer}");
        Line($"findstr.exe {(ignoreCase ? "/i " : "")}/r /x \"{variable}={pattern}\" {answer} >nul || goto {retry}");
    }

    /// <summary>Recria um arquivo auxiliar no PE com um bloco de <c>echo</c>.</summary>
    public void Embed(string path, IEnumerable<string> lines, bool escape)
    {
        Line($">{path} (");
        foreach (var line in UnattendWinPeScriptBuilder.Echo(lines, escape))
            Line($"    {line}");
        Line(")");
    }

    public IReadOnlyList<string> ToLines() => UnattendWinPeScriptBuilder.SplitLines(_text.ToString());
}
