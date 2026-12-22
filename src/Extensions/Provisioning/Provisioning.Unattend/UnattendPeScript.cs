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
    /// Pergunta no PE e volta a <paramref name="retry"/> se a resposta não for <paramref name="word"/> ou, sem ela,
    /// um número de 0 a 99; com <paramref name="orNumber"/>, valem os dois. A resposta é lida de um arquivo como variável de <c>for</c>, que o <c>cmd</c> não
    /// interpreta: aspas ou <c>&amp;</c> digitados não são executados. O Windows PE não tem <c>findstr</c>.
    /// </summary>
    public void Ask(string variable, string prompt, string retry, string? word = null, bool orNumber = false)
    {
        const string answer = @"X:\answer.txt";
        Line($"set \"{variable}=\"");
        Line($"set /p \"{variable}={prompt}\" || goto {retry}");
        Line($"set {variable}>{answer}");
        Line("set \"ANSWER_OK=\"");
        var read = $"for /f \"usebackq tokens=1* delims==\" %%a in (\"{answer}\") do ";
        if (word is null || orNumber)
            Line(read + "for /l %%n in (0,1,99) do if \"%%b\"==\"%%n\" set \"ANSWER_OK=1\"");
        if (word is not null)
            Line(read + $"if /i \"%%b\"==\"{word}\" set \"ANSWER_OK=1\"");
        Line($"if not defined ANSWER_OK goto {retry}");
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
