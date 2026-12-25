using System.Text.RegularExpressions;
using Xunit;

namespace WinProvision.Gui.Tests;

/// <summary>
/// Impede que novos textos visíveis em português com acento sejam gravados direto em <c>.axaml</c> ou <c>.cs</c>
/// da GUI fora do sistema de idiomas (<c>{t:Translate ...}</c> ou <c>Localizer.T(...)</c>).
/// <para>
/// Limite conhecido: a detecção por acento (<c>[À-ÿ]</c>, excluindo <c>×</c> e <c>÷</c>) não captura palavras
/// em português sem acento (ex.: <c>Voltar</c>, <c>Fechar</c>, <c>Mais</c>, <c>Remover</c>). Revisão de código
/// continua necessária para esses casos.
/// </para>
/// </summary>
public sealed class NoHardcodedPortugueseTests
{
    private readonly record struct ExceptionEntry(string File, string Text, string Reason);

    // Exceções estritas por arquivo e texto literal. Toda entrada precisa existir no código; entradas obsoletas falham o teste.
    private static readonly ExceptionEntry[] AllowedExceptions =
    [
        // Pendentes: arquivos alterados pelos PRs 44 a 48 (não modificados nesta branch).
        new("src/Apps/WinProvision.Gui/App.axaml.cs", @"A instalação criou estes atalhos. Excluir? A escolha fica salva e vale nas próximas instalações; para mudar, use Gerenciar atalhos em Operações de pacotes.\n{names}", "Pendente (PRs 44-48)"),
        new("src/Apps/WinProvision.Gui/App.axaml.cs", @"Não foi possível excluir:\n", "Pendente (PRs 44-48)"),
        new("src/Apps/WinProvision.Gui/App.axaml.cs", "Redefinir configurações", "Pendente (PRs 44-48)"),
        new("src/Apps/WinProvision.Gui/App.axaml.cs", "Atualização disponível", "Pendente (PRs 44-48)"),
        new("src/Apps/WinProvision.Gui/App.axaml.cs", "Disposição do menu não gravada: ", "Log interno; pendente (PRs 44-48)"),
        new("src/Apps/WinProvision.Gui/App.axaml.cs", "Verificação de integridade", "Pendente (PRs 44-48)"),
        new("src/Apps/WinProvision.Gui/App.axaml.cs", @"Algumas ferramentas da pasta Tools estão ausentes ou foram alteradas. Reinstale o WinProvision.\n\n", "Pendente (PRs 44-48)"),
        new("src/Apps/WinProvision.Gui/App.axaml.cs", "Novidades desta versão", "Pendente (PRs 44-48)"),
        new("src/Apps/WinProvision.Gui/App.axaml.cs", "Coleta periódica de ícones locais: {result.Extracted} extraídos, {result.Skipped} ignorados, {result.Failed} falhas ({result.TotalBytes / 1024} KB).", "Log interno; pendente (PRs 44-48)"),
        new("src/Apps/WinProvision.Gui/App.axaml.cs", "Backup automático: ", "Log interno; pendente (PRs 44-48)"),
        new("src/Apps/WinProvision.Gui/Features/Installed/InstalledSoftwarePage.cs", "Sobras: não removido {removal.Item.Target}: {removal.Error}", "Log interno; pendente (PRs 44-48)"),

        // Formatos de arquivo gerado (não são texto de tela).
        new("src/Apps/WinProvision.Gui/Features/Bundles/BundleInstallScript.cs", "     WinProvision Store - Script de instalação de pacotes", "Formato de script PowerShell gerado"),
        new("src/Apps/WinProvision.Gui/Features/Bundles/BundleInstallScript.cs", "  - A instalação por script é menos confiável que importar a coleção no WinProvision Store.", "Formato de script PowerShell gerado"),
        new("src/Apps/WinProvision.Gui/Features/Bundles/BundleInstallScript.cs", "  - Os pacotes usam as opções definidas no momento da criação deste script.", "Formato de script PowerShell gerado"),
        new("src/Apps/WinProvision.Gui/Features/Bundles/BundleInstallScript.cs", "  - Alguns pacotes podem exigir elevação. Considere executar este script como administrador.", "Formato de script PowerShell gerado"),
        new("src/Apps/WinProvision.Gui/Features/Bundles/BundleInstallScript.cs", "  - Use o parâmetro /DisablePausePrompts para pular as pausas.", "Formato de script PowerShell gerado"),
        new("src/Apps/WinProvision.Gui/Features/Bundles/BundleInstallScript.cs", "Este script tentará instalar os seguintes pacotes:", "Formato de script PowerShell gerado"),
        new("src/Apps/WinProvision.Gui/Shared/Models/PackageCsvWriter.cs", "Nome,ID,Versão,Nova versão,Fonte,Provedor", "Cabeçalho de formato CSV gerado"),

        // Expressões regulares que leem títulos devolvidos pelo Windows Update.
        new("src/Apps/WinProvision.Gui/Features/Extensions/Updates/WindowsUpdatesViewModel.cs", @"\s*(?:[-–]\s*|\()(?:Version|Versão)\s+(\d+(?:\.\d+){2,})\)?", "Regex de parsing do Windows Update"),
        new("src/Apps/WinProvision.Gui/Features/Extensions/Updates/WindowsUpdatesViewModel.cs", @",?\s*(?:version|versão)\s+2\dH[12]\b", "Regex de parsing do Windows Update"),

        // Nome próprio de autor e atribuição de licença/componente.
        new("src/Apps/WinProvision.Gui/Features/More/AboutDialog.cs", "MIT — Martí Climent / Devolutions", "Nome próprio do autor (atribuição MIT)"),
        new("src/Apps/WinProvision.Gui/Features/More/AboutDialog.cs", "WixToolset.BootstrapperApplicationApi (5.0.2, redistribuído no instalador Setup.exe)", "Atribuição de dependência no diálogo Sobre"),

        // Mensagem exclusiva de log técnico.
        new("src/Apps/WinProvision.Gui/Features/Provisioning/ProvisioningViewModel.cs", "gravação falhou em '{ex.Data[ProvisioningLibrary.PathDataKey] ?? _library.Directory}': {ex.GetType().Name}: {ex.Message}", "Log técnico interno"),
    ];

    private static readonly Regex AccentedLetterRegex = new(@"[\u00C0-\u00D6\u00D8-\u00F6\u00F8-\u00FF]", RegexOptions.Compiled);
    private static readonly Regex CSharpStringRegex = new(@"(?:\$@|@\$|@|\$)?""((?:\\.|[^""\\])*)""", RegexOptions.Compiled);
    private static readonly Regex XmlCommentRegex = new(@"<!--[\s\S]*?-->", RegexOptions.Compiled);
    private static readonly Regex TranslateMarkupRegex = new(@"\{t:Translate\s+[^}]*\}", RegexOptions.Compiled);

    private static string RepoRoot => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    private static string GuiRoot => Path.Combine(RepoRoot, "src", "Apps", "WinProvision.Gui");

    [Fact]
    public void GuiHasNoUnapprovedHardcodedAccentedText()
    {
        var allowed = AllowedExceptions.ToHashSet();
        var usedExceptions = new HashSet<ExceptionEntry>();
        var violations = new List<string>();

        foreach (string file in Directory.EnumerateFiles(GuiRoot, "*.*", SearchOption.AllDirectories)
                     .OrderBy(p => p, StringComparer.Ordinal))
        {
            string ext = Path.GetExtension(file);
            if (ext is not (".axaml" or ".cs"))
                continue;
            if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") ||
                file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
                continue;

            string rel = Path.GetRelativePath(RepoRoot, file).Replace('\\', '/');
            string content = File.ReadAllText(file);

            if (ext == ".axaml")
                ScanAxaml(rel, content, allowed, usedExceptions, violations);
            else
                ScanCSharp(rel, content, allowed, usedExceptions, violations);
        }

        var stale = AllowedExceptions.Where(e => !usedExceptions.Contains(e)).ToList();

        Assert.True(violations.Count == 0,
            "Texto com acento fora do sistema de idiomas:\n  " + string.Join("\n  ", violations));

        Assert.True(stale.Count == 0,
            "Exceções obsoletas (não encontradas mais no código):\n  "
            + string.Join("\n  ", stale.Select(e => $"{e.File}: \"{e.Text}\" ({e.Reason})")));
    }

    private static void ScanAxaml(
        string rel,
        string content,
        HashSet<ExceptionEntry> allowed,
        HashSet<ExceptionEntry> usedExceptions,
        List<string> violations)
    {
        // Preserva quebras de linha ao mascarar comentários XML para manter os números de linha exatos.
        string withoutComments = XmlCommentRegex.Replace(content, m =>
            new string(m.Value.Select(ch => ch is '\n' or '\r' ? ch : ' ').ToArray()));

        string[] lines = withoutComments.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = TranslateMarkupRegex.Replace(lines[i], "");
            if (!AccentedLetterRegex.IsMatch(line))
                continue;

            string text = line.Trim();
            var match = allowed.FirstOrDefault(e => e.File == rel && text.Contains(e.Text, StringComparison.Ordinal));
            if (match.File is not null)
            {
                usedExceptions.Add(match);
                continue;
            }

            violations.Add($"{rel}:{i + 1}: \"{text}\"");
        }
    }

    private static void ScanCSharp(
        string rel,
        string content,
        HashSet<ExceptionEntry> allowed,
        HashSet<ExceptionEntry> usedExceptions,
        List<string> violations)
    {
        string[] lines = content.Split('\n');
        bool inBlockComment = false;
        for (int i = 0; i < lines.Length; i++)
        {
            string raw = lines[i];
            string trimmed = raw.TrimStart();
            if (inBlockComment)
            {
                if (trimmed.Contains("*/", StringComparison.Ordinal))
                    inBlockComment = false;
                continue;
            }

            if (trimmed.StartsWith("/*", StringComparison.Ordinal))
            {
                if (!trimmed.Contains("*/", StringComparison.Ordinal))
                    inBlockComment = true;
                continue;
            }

            if (trimmed.StartsWith("//", StringComparison.Ordinal) ||
                trimmed.Contains("SuppressMessage", StringComparison.Ordinal) ||
                trimmed.Contains("Localizer.T(", StringComparison.Ordinal))
                continue;

            int commentIndex = raw.IndexOf("//", StringComparison.Ordinal);
            string code = commentIndex >= 0 ? raw[..commentIndex] : raw;
            if (!AccentedLetterRegex.IsMatch(code))
                continue;

            foreach (Match m in CSharpStringRegex.Matches(code))
            {
                string value = m.Groups[1].Value;
                if (!AccentedLetterRegex.IsMatch(value))
                    continue;

                var match = allowed.FirstOrDefault(e => e.File == rel && e.Text == value);
                if (match.File is not null)
                {
                    usedExceptions.Add(match);
                    continue;
                }

                violations.Add($"{rel}:{i + 1}: \"{value}\"");
            }
        }
    }
}
