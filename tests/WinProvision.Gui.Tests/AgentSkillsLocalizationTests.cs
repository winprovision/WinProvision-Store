using System.Text.Json;
using System.Text.RegularExpressions;
using WinProvision.Extensions.AgentSkills;
using Xunit;

namespace WinProvision.Gui.Tests;

[CollectionDefinition("AgentSkillsLocalization", DisableParallelization = true)]
public sealed class AgentSkillsLocalizationCollection;

/// <summary>
/// Garante que o módulo Agent Skills usa o idioma configurado no aplicativo, não cita <c>UniGetUI</c> nos textos
/// traduzidos e mantém toda chave literal passada a <c>CoreTools.Translate</c> em <c>en</c> e <c>pt-BR</c>.
/// </summary>
[Collection("AgentSkillsLocalization")]
public sealed class AgentSkillsLocalizationTests
{
    private static readonly Regex TranslateCallRegex = new(
        @"CoreTools\.Translate\(\s*""((?:[^""\\]|\\.)*)""",
        RegexOptions.Compiled);

    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static string RepoRoot => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    private static string LanguagesRoot => Path.Combine(RepoRoot, "src", "Languages");

    private static string ModuleRoot => Path.Combine(RepoRoot, "src", "Extensions", "Extensions.AgentSkills");

    [Fact]
    public void EveryTranslateLiteralExistsInEnglishAndPortuguese()
    {
        HashSet<string> enKeys = ReadLocaleKeys("en");
        HashSet<string> ptKeys = ReadLocaleKeys("pt-BR");
        var missing = new List<string>();

        foreach (string file in Directory.EnumerateFiles(ModuleRoot, "*.cs", SearchOption.AllDirectories)
                     .OrderBy(p => p, StringComparer.Ordinal))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") ||
                file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
                continue;

            string rel = Path.GetRelativePath(RepoRoot, file).Replace('\\', '/');
            string text = File.ReadAllText(file);
            foreach (Match match in TranslateCallRegex.Matches(text))
            {
                string key = Regex.Unescape(match.Groups[1].Value);
                if (!enKeys.Contains(key))
                    missing.Add($"{rel}: ausente em en: \"{key}\"");
                if (!ptKeys.Contains(key))
                    missing.Add($"{rel}: ausente em pt-BR: \"{key}\"");
            }
        }

        Assert.True(missing.Count == 0,
            "Chaves passadas a CoreTools.Translate sem entrada nos arquivos de idioma:\n  "
            + string.Join("\n  ", missing));
    }

    [Fact]
    public void AgentSkillsModuleJsonContainsNoUniGetUIBranding()
    {
        var hits = new List<string>();
        foreach (string localeDir in Directory.GetDirectories(LanguagesRoot).OrderBy(p => p, StringComparer.Ordinal))
        {
            string locale = Path.GetFileName(localeDir);
            string file = Path.Combine(localeDir, "Modules", "AgentSkills.json");
            if (!File.Exists(file))
                continue;

            using var doc = JsonDocument.Parse(File.ReadAllText(file), JsonOptions);
            foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.String
                    && (prop.Value.GetString()?.Contains("UniGetUI", StringComparison.OrdinalIgnoreCase) ?? false))
                {
                    hits.Add($"[{locale}] Modules/AgentSkills.json: chave \"{prop.Name}\" contém UniGetUI no valor");
                }
            }
        }

        Assert.True(hits.Count == 0,
            "Valores de Modules/AgentSkills.json citando UniGetUI:\n  " + string.Join("\n  ", hits));
    }

    [Fact]
    public void CoreToolsTranslateUsesConfiguredTranslatorAndFallsBackToEnglish()
    {
        Func<string, string>? previous = AgentSkillsLocalization.Translator;
        try
        {
            AgentSkillsLocalization.Translator = null;
            Assert.Equal("Enabled", CoreTools.Translate("Enabled"));
            Assert.Equal("Enabled foo in bar", CoreTools.Translate("Enabled {0} in {1}", "foo", "bar"));

            AgentSkillsLocalization.Translator = key => key switch
            {
                "Enabled" => "Ativado",
                "Enabled {0} in {1}" => "{0} ativado em {1}",
                _ => key,
            };
            Assert.Equal("Ativado", CoreTools.Translate("Enabled"));
            Assert.Equal("foo ativado em bar", CoreTools.Translate("Enabled {0} in {1}", "foo", "bar"));
        }
        finally
        {
            AgentSkillsLocalization.Translator = previous;
        }
    }

    private static HashSet<string> ReadLocaleKeys(string locale)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        string dir = Path.Combine(LanguagesRoot, locale);
        foreach (string file in Directory.EnumerateFiles(dir, "*.json", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(file).Equals("_language.json", StringComparison.OrdinalIgnoreCase))
                continue;

            using var doc = JsonDocument.Parse(File.ReadAllText(file), JsonOptions);
            foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.String)
                    keys.Add(prop.Name);
            }
        }

        return keys;
    }
}
