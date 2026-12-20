using System.Text.Json;
using System.Text.Json.Nodes;
using WinProvision.Contracts.Operations;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>
/// Mescla no <c>settings.json</c> do Windows Terminal apenas o que o perfil define. O resto do arquivo é mantido e o
/// original vai para um <c>.bak</c> (que também guarda os comentários, perdidos na regravação).
/// </summary>
public sealed class TerminalSettingsApplier(string? localAppData = null)
{
    private const string PowerShellCoreGuid = "{574e775e-4f2a-5b96-ac1e-a2962a402336}";
    private const string WindowsPowerShellGuid = "{61c54bbd-c2c6-5271-96e7-009a87ff44bf}";
    private const string CommandPromptGuid = "{0caa0dad-35be-5f56-a8ff-afceeeaa6101}";

    private static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private readonly string _root = localAppData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    /// <summary>Estável, Preview e instalação sem pacote: só os presentes neste usuário.</summary>
    public IReadOnlyList<string> SettingsFiles()
    {
        string[] packaged =
        [
            Path.Combine(_root, "Packages", "Microsoft.WindowsTerminal_8wekyb3d8bbwe"),
            Path.Combine(_root, "Packages", "Microsoft.WindowsTerminalPreview_8wekyb3d8bbwe"),
        ];
        var files = packaged.Where(Directory.Exists).Select(p => Path.Combine(p, "LocalState", "settings.json")).ToList();
        var unpackaged = Path.Combine(_root, "Microsoft", "Windows Terminal", "settings.json");
        if (File.Exists(unpackaged))
            files.Add(unpackaged);
        return files;
    }

    public OperationResult Apply(TerminalSection terminal)
    {
        ArgumentNullException.ThrowIfNull(terminal);
        var files = SettingsFiles();
        if (files.Count == 0)
            return Warning("o Windows Terminal não está instalado; nada foi alterado.");

        var warnings = new List<string>();
        foreach (var file in files)
        {
            try
            {
                var original = File.Exists(file) ? File.ReadAllText(file) : null;
                if (original is null || original.Trim().Length == 0)
                    original = null;
                if ((original is null ? new JsonObject() : JsonNode.Parse(original, documentOptions: Lenient)) is not JsonObject root)
                    return Invalid(file);

                var before = root.ToJsonString();
                if (Merge(root, terminal) is { } warning)
                    warnings.Add(warning);
                if (root.ToJsonString() == before)
                    continue;

                Write(file, root, original is not null);
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
            {
                return Invalid(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return OperationResult.Fail(OperationErrorCode.Unknown, $"não foi possível gravar o settings.json do Terminal: {ex.Message}");
            }
        }

        return warnings.Count == 0 ? OperationResult.Ok() : Warning(string.Join(" ", warnings.Distinct()));
    }

    /// <summary>Altera <paramref name="root"/> e devolve um aviso quando algo não pôde ser aplicado.</summary>
    public static string? Merge(JsonObject root, TerminalSection terminal)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(terminal);
        string? warning = null;

        if (terminal.DefaultProfile is { } wanted)
        {
            if (Resolve(root, wanted) is { } id)
                root["defaultProfile"] = id;
            else
                warning = "nenhum perfil WSL foi encontrado no Terminal; o perfil padrão não mudou.";
        }

        if (terminal is { ColorScheme: null, FontFace: null, FontSize: null })
            return warning;

        // Formato antigo: "profiles" era a própria lista.
        if (root["profiles"] is JsonArray list)
        {
            root.Remove("profiles");
            root["profiles"] = new JsonObject { ["list"] = list };
        }

        var defaults = Child(Child(root, "profiles"), "defaults");
        if (terminal.ColorScheme is { } scheme)
            defaults["colorScheme"] = scheme;
        if (terminal.FontFace is not null || terminal.FontSize is not null)
        {
            var font = Child(defaults, "font");
            if (terminal.FontFace is { } face)
                font["face"] = face;
            if (terminal.FontSize is { } size)
                font["size"] = size;
        }

        return warning;
    }

    private static JsonObject Child(JsonObject parent, string name)
    {
        if (parent[name] is JsonObject child)
            return child;
        // Um valor de outro tipo não é sobrescrito: o arquivo é do usuário.
        if (parent[name] is not null)
            throw new InvalidOperationException(name);
        child = [];
        parent[name] = child;
        return child;
    }

    private static string? Resolve(JsonObject root, string wanted) => wanted.ToUpperInvariant() switch
    {
        "POWERSHELL" => FindBySource(root, "Windows.Terminal.PowershellCore") ?? PowerShellCoreGuid,
        "WINDOWSPOWERSHELL" => WindowsPowerShellGuid,
        "CMD" => CommandPromptGuid,
        "WSL" => FindBySource(root, "Windows.Terminal.Wsl") ?? FindBySource(root, "Microsoft.WSL"),
        _ => wanted,
    };

    private static string? FindBySource(JsonObject root, string source)
    {
        var list = root["profiles"] as JsonArray ?? (root["profiles"] as JsonObject)?["list"] as JsonArray;
        return list?.OfType<JsonObject>()
            .Where(p => Text(p["source"]) == source && !(p["hidden"] is JsonValue hidden && hidden.TryGetValue<bool>(out var h) && h))
            .Select(p => Text(p["guid"]) ?? Text(p["name"]))
            .FirstOrDefault(id => id is not null);
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static void Write(string file, JsonObject root, bool backup)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        if (backup)
        {
            // O primeiro .bak é o original do usuário: as próximas execuções não o sobrescrevem.
            var copy = file + ".bak";
            if (File.Exists(copy))
                copy = $"{file}.{DateTime.Now:yyyyMMddHHmmssfff}.bak";
            File.Copy(file, copy);
        }

        var temporary = file + ".tmp";
        using (var stream = File.Create(temporary))
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            root.WriteTo(writer);
        }

        File.Move(temporary, file, overwrite: true);
    }

    private static OperationResult Invalid(string file) =>
        OperationResult.Fail(OperationErrorCode.InvalidArgument, $"'{file}' não pôde ser lido como settings.json; nada foi alterado nele.");

    private static OperationResult Warning(string message) => new(OperationStatus.PartialSuccess, Message: message);
}
