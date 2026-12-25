using System.Text.Json;
using System.Text.RegularExpressions;
using WinProvision.Platform.Localization;
using Xunit;

namespace WinProvision.Platform.Tests;

public sealed class LocalizationTests : IDisposable
{
    private static readonly string[] ExpectedLocales = ["en", "es", "pt-BR"];
    private static readonly Regex PlaceholderRegex = new(@"\{\d+\}", RegexOptions.Compiled);
    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly string _temp =Path.Combine(Path.GetTempPath(), "wp-loc-" + Guid.NewGuid().ToString("N"));

    private static string RealLanguagesRoot => Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Languages"));

    public void Dispose()
    {
        if (Directory.Exists(_temp))
            Directory.Delete(_temp, recursive: true);
    }

    private void WriteFile(string relative, string content)
    {
        string path = Path.Combine(_temp, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    [Fact]
    public void RealLanguageFilesLoadPerLocaleFolder()
    {
        var en = LanguageEngine.Load(RealLanguagesRoot, "en");
        var ptBr = LanguageEngine.Load(RealLanguagesRoot, "pt-br");

        Assert.Equal("en", en.Locale);
        Assert.Equal("pt-BR", ptBr.Locale);
        Assert.Equal("Enabled", en.Translate("Enabled"));
        Assert.Equal("Ativado", ptBr.Translate("Enabled"));
    }

    [Fact]
    public void ResolvesExactBaseAndFallbackLocales()
    {
        Assert.Equal("pt-BR", LanguageEngine.Resolve(RealLanguagesRoot, "PT_br"));
        Assert.Equal("pt-BR", LanguageEngine.Resolve(RealLanguagesRoot, "pt"));
        Assert.Equal("en", LanguageEngine.Resolve(RealLanguagesRoot, "xx-YY"));
        Assert.Equal("en", LanguageEngine.Resolve(RealLanguagesRoot, ""));
    }

    [Fact]
    public void ListsAvailableLocalesAlphabetically()
    {
        // Pastas próprias do teste: um idioma novo em src/Languages não exige mudar este arquivo.
        WriteFile("pt-BR/Common.json", "{}");
        WriteFile("es/Common.json", "{}");
        WriteFile("en/Common.json", "{}");

        Assert.Equal(ExpectedLocales, LanguageEngine.AvailableLocales(_temp));
    }

    [Fact]
    public void MissingKeyReturnsKeyAndEmptyKeyReturnsEmpty()
    {
        var en = LanguageEngine.Load(RealLanguagesRoot, "en");

        Assert.Equal("Chave que nao existe 123", en.Translate("Chave que nao existe 123"));
        Assert.Equal("", en.Translate(""));
    }

    [Fact]
    public void ReplacesNumberedPlaceholders()
    {
        WriteFile("en/strings.json", """{ "{0} of {1} operations completed": "{0} of {1} operations completed" }""");
        var engine = LanguageEngine.Load(_temp, "en");

        Assert.Equal("2 of 5 operations completed", engine.Translate("{0} of {1} operations completed", "2", "5"));
    }

    [Fact]
    public void MergesJsonFilesInSubfoldersRecursively()
    {
        WriteFile("pt-BR/strings.json", """{ "Open": "Abrir" }""");
        WriteFile("pt-BR/Packages/extra.json", """{ "Install": "Instalar", }""");
        WriteFile("pt-BR/Packages/Deep/more.json", """
            // comentario permitido
            { "Remove": "Remover" }
            """);

        var engine = LanguageEngine.Load(_temp, "pt-br");

        Assert.Equal("Abrir", engine.Translate("Open"));
        Assert.Equal("Instalar", engine.Translate("Install"));
        Assert.Equal("Remover", engine.Translate("Remove"));
    }

    [Fact]
    public void MissingLanguagesFolderKeepsKeysReadable()
    {
        var engine = LanguageEngine.Load(Path.Combine(_temp, "nao-existe"), "pt-br");

        Assert.Equal("Enabled", engine.Translate("Enabled"));
    }

    [Fact]
    public void MissingTranslationFallsBackToEnglishPerKey()
    {
        WriteFile("en/strings.json", """{ "Open": "Open", "Close": "Close" }""");
        WriteFile("fr/strings.json", """{ "Open": "Ouvrir" }""");

        var engine = LanguageEngine.Load(_temp, "fr");

        Assert.Equal("Ouvrir", engine.Translate("Open"));
        Assert.Equal("Close", engine.Translate("Close"));
        Assert.Equal("Missing", engine.Translate("Missing"));
    }

    [Fact]
    public void LocalizerInitializeSwitchesCurrentLanguage()
    {
        try
        {
            WriteFile("pt-BR/strings.json", """{ "Enabled": "Ativado" }""");
            WriteFile("en/strings.json", """{ "Enabled": "Enabled" }""");

            Assert.Equal("Ativado", Localizer.Initialize("pt-br", _temp).Translate("Enabled"));
            Assert.Equal("Enabled", Localizer.Initialize("en", _temp).Translate("Enabled"));
        }
        finally
        {
            Localizer.Initialize(Localizer.DefaultLocale, RealLanguagesRoot);
        }
    }

    [Fact]
    public void AllLocalesHaveSameRelativeFiles()
    {
        IReadOnlyList<string> locales = LanguageEngine.AvailableLocales(RealLanguagesRoot);
        Assert.Contains(LanguageEngine.FallbackLocale, locales);

        string refLocale = LanguageEngine.FallbackLocale;
        HashSet<string> refFiles = EnumerateTranslationFiles(Path.Combine(RealLanguagesRoot, refLocale))
            .ToHashSet(StringComparer.Ordinal);
        Assert.NotEmpty(refFiles);

        var errors = new List<string>();
        foreach (string locale in locales)
        {
            if (locale.Equals(refLocale, StringComparison.OrdinalIgnoreCase))
                continue;

            HashSet<string> localeFiles = EnumerateTranslationFiles(Path.Combine(RealLanguagesRoot, locale))
                .ToHashSet(StringComparer.Ordinal);

            foreach (string missing in refFiles.Except(localeFiles, StringComparer.Ordinal).OrderBy(p => p, StringComparer.Ordinal))
                errors.Add($"[{locale}] arquivo ausente: {missing}");

            foreach (string extra in localeFiles.Except(refFiles, StringComparer.Ordinal).OrderBy(p => p, StringComparer.Ordinal))
                errors.Add($"[{locale}] arquivo excedente (não existe em {refLocale}): {extra}");
        }

        Assert.True(errors.Count == 0, "Diferenças de arquivos entre idiomas:\n  " + string.Join("\n  ", errors));
    }

    [Fact]
    public void EachFileHasSameKeysAcrossAllLocales()
    {
        IReadOnlyList<string> locales = LanguageEngine.AvailableLocales(RealLanguagesRoot);
        string refLocale = LanguageEngine.FallbackLocale;
        string refDir = Path.Combine(RealLanguagesRoot, refLocale);

        var errors = new List<string>();
        foreach (string relFile in EnumerateTranslationFiles(refDir))
        {
            HashSet<string> refKeys = ReadJsonEntries(Path.Combine(refDir, relFile))
                .Select(e => e.Key)
                .ToHashSet(StringComparer.Ordinal);

            foreach (string locale in locales)
            {
                if (locale.Equals(refLocale, StringComparison.OrdinalIgnoreCase))
                    continue;

                string localeFile = Path.Combine(RealLanguagesRoot, locale, relFile);
                if (!File.Exists(localeFile))
                {
                    errors.Add($"[{locale}] arquivo ausente: {relFile}");
                    continue;
                }

                HashSet<string> localeKeys = ReadJsonEntries(localeFile)
                    .Select(e => e.Key)
                    .ToHashSet(StringComparer.Ordinal);

                foreach (string missing in refKeys.Except(localeKeys, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal))
                    errors.Add($"[{locale}] {relFile}: chave ausente \"{missing}\"");

                foreach (string extra in localeKeys.Except(refKeys, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal))
                    errors.Add($"[{locale}] {relFile}: chave excedente \"{extra}\"");
            }
        }

        Assert.True(errors.Count == 0, "Diferenças de chaves entre idiomas:\n  " + string.Join("\n  ", errors));
    }

    [Fact]
    public void NoDuplicateKeysWithinOrAcrossFilesInLocale()
    {
        IReadOnlyList<string> locales = LanguageEngine.AvailableLocales(RealLanguagesRoot);
        var errors = new List<string>();

        foreach (string locale in locales)
        {
            string localeDir = Path.Combine(RealLanguagesRoot, locale);
            var seen = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (string relFile in EnumerateTranslationFiles(localeDir))
            {
                foreach ((string key, _) in ReadJsonEntries(Path.Combine(localeDir, relFile)))
                {
                    if (seen.TryGetValue(key, out string? firstFile))
                    {
                        string detail = firstFile.Equals(relFile, StringComparison.Ordinal)
                            ? $"chave duplicada no mesmo arquivo"
                            : $"chave duplicada (já definida em {firstFile})";
                        errors.Add($"[{locale}] {relFile}: {detail} \"{key}\"");
                    }
                    else
                    {
                        seen[key] = relFile;
                    }
                }
            }
        }

        Assert.True(errors.Count == 0, "Chaves duplicadas encontradas:\n  " + string.Join("\n  ", errors));
    }

    [Fact]
    public void PlaceholdersMatchReferenceTranslationInAllLocales()
    {
        IReadOnlyList<string> locales = LanguageEngine.AvailableLocales(RealLanguagesRoot);
        string refLocale = LanguageEngine.FallbackLocale;
        string refDir = Path.Combine(RealLanguagesRoot, refLocale);

        var errors = new List<string>();
        foreach (string relFile in EnumerateTranslationFiles(refDir))
        {
            var refEntries = ReadJsonEntries(Path.Combine(refDir, relFile))
                .GroupBy(e => e.Key, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First().Value, StringComparer.Ordinal);

            foreach (string locale in locales)
            {
                if (locale.Equals(refLocale, StringComparison.OrdinalIgnoreCase))
                    continue;

                string localeFile = Path.Combine(RealLanguagesRoot, locale, relFile);
                if (!File.Exists(localeFile))
                    continue;

                foreach ((string key, string value) in ReadJsonEntries(localeFile))
                {
                    if (!refEntries.TryGetValue(key, out string? refValue))
                        continue;

                    string[] expected = ExtractPlaceholders(refValue);
                    string[] actual = ExtractPlaceholders(value);
                    if (!expected.SequenceEqual(actual, StringComparer.Ordinal))
                    {
                        errors.Add(
                            $"[{locale}] {relFile}: chave \"{key}\" com marcadores divergentes " +
                            $"(esperado [{string.Join(", ", expected)}], encontrado [{string.Join(", ", actual)}])");
                    }
                }
            }
        }

        Assert.True(errors.Count == 0, "Marcadores de formatação divergentes:\n  " + string.Join("\n  ", errors));
    }

    [Fact]
    public void GetDisplayNameReadsMetadataFileForRealAndCustomLocales()
    {
        Assert.Equal("English", LanguageEngine.GetDisplayName(RealLanguagesRoot, "en"));
        Assert.Equal("Português (Brasil)", LanguageEngine.GetDisplayName(RealLanguagesRoot, "pt-BR"));

        WriteFile("es/_language.json", """{ "name": "Español" }""");
        WriteFile("es/Common.json", """{ "Enabled": "Activado" }""");

        Assert.Contains("es", LanguageEngine.AvailableLocales(_temp));
        Assert.Equal("Español", LanguageEngine.GetDisplayName(_temp, "es"));
    }

    [Fact]
    public void GetDisplayNameFallsBackToFolderCodeWhenMissingOrInvalid()
    {
        WriteFile("fr/Common.json", """{ "Enabled": "Activé" }""");
        WriteFile("de/_language.json", """{ "other": "Deutsch" }""");
        WriteFile("it/_language.json", """{ "name": "   " }""");
        WriteFile("ja/_language.json", """{ "name": 123 }""");
        WriteFile("ko/_language.json", """{ invalid json""");

        Assert.Equal("fr", LanguageEngine.GetDisplayName(_temp, "fr"));
        Assert.Equal("de", LanguageEngine.GetDisplayName(_temp, "de"));
        Assert.Equal("it", LanguageEngine.GetDisplayName(_temp, "it"));
        Assert.Equal("ja", LanguageEngine.GetDisplayName(_temp, "ja"));
        Assert.Equal("ko", LanguageEngine.GetDisplayName(_temp, "ko"));
    }

    [Fact]
    public void MetadataFileNameKeyIsNotLoadedAsTranslation()
    {
        WriteFile("en/_language.json", """{ "name": "English" }""");
        WriteFile("en/Common.json", """{ "Enabled": "Enabled" }""");
        WriteFile("pt-BR/_language.json", """{ "name": "Português (Brasil)" }""");
        WriteFile("pt-BR/Common.json", """{ "Enabled": "Ativado" }""");

        var tempEngine = LanguageEngine.Load(_temp, "pt-BR");
        Assert.Equal("name", tempEngine.Translate("name"));
        Assert.Equal("Ativado", tempEngine.Translate("Enabled"));

        var realPt = LanguageEngine.Load(RealLanguagesRoot, "pt-BR");
        var realEn = LanguageEngine.Load(RealLanguagesRoot, "en");
        Assert.NotEqual("Português (Brasil)", realPt.Translate("name"));
        Assert.NotEqual("English", realEn.Translate("name"));
    }

    private static string[] EnumerateTranslationFiles(string localeDir) =>
        Directory.EnumerateFiles(localeDir, "*.json", SearchOption.AllDirectories)
            .Where(path => !Path.GetFileName(path).Equals(LanguageEngine.MetadataFileName, StringComparison.OrdinalIgnoreCase))
            .Select(path => Path.GetRelativePath(localeDir, path).Replace('\\', '/'))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();

    private static List<(string Key, string Value)> ReadJsonEntries(string filePath)
    {
        var entries = new List<(string Key, string Value)>();
        using FileStream stream = File.OpenRead(filePath);
        using JsonDocument document = JsonDocument.Parse(stream, JsonOptions);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            return entries;

        foreach (JsonProperty property in document.RootElement.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.String)
                entries.Add((property.Name, property.Value.GetString() ?? ""));
        }

        return entries;
    }

    private static string[] ExtractPlaceholders(string text) =>
        PlaceholderRegex.Matches(text)
            .Select(m => m.Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(p => int.Parse(p.AsSpan(1, p.Length - 2), System.Globalization.CultureInfo.InvariantCulture))
            .ToArray();
}
