using System.Globalization;
using WinProvision.Contracts.Diagnostics;
using WinProvision.Platform.Scheduler;
using WinProvision.Providers.Provisioning.Office;
using WinProvision.Providers.Provisioning.Unattend;

namespace WinProvision.Cli.Parsing;

/// <summary>Erro de sintaxe ou de argumento. A CLI termina com o código de saída <c>2</c>.</summary>
public sealed class CliUsageException(string message) : Exception(message);

/// <summary>Linha de comando já validada: verbo canônico, subcomando, posicionais e opções.</summary>
public sealed record CliArguments(
    string Verb,
    string? Subcommand,
    IReadOnlyList<string> Positionals,
    IReadOnlyDictionary<string, string?> Options,
    bool ShowHelp = false,
    bool ShowVersion = false)
{
    public static CliArguments Help { get; } =
        new(string.Empty, null, [], new Dictionary<string, string?>(), ShowHelp: true);

    public bool Has(string option) => Options.ContainsKey(option);

    public string? Value(string option) => Options.TryGetValue(option, out var value) ? value : null;

    public string? Positional(int index) => index < Positionals.Count ? Positionals[index] : null;
}

/// <summary>
/// Parser de linha de comando sem reflexão, no estilo <c>winget</c> / <c>store.exe</c>.
/// Aceita <c>--opcao valor</c> e <c>--opcao=valor</c>. Valida verbo, opções permitidas por verbo, aridade e valores.
/// </summary>
public static class CliParser
{
    public const int MaxLimit = 1000;

    private static readonly Dictionary<string, string> VerbAliases = new(StringComparer.Ordinal)
    {
        ["installed"] = "list",
        ["update"] = "upgrade",
    };

    private static readonly HashSet<string> ValueOptions = new(StringComparer.Ordinal)
    {
        "source", "query", "limit", "version", "scope", "override", "provider", "name", "url", "phase", "level", "lines",
        "interval", "file", "to", "from", "out", "dir", "port", "pin",
        "product", "arch", "channel", "lang", "exclude", "odt-url", "odt-sha256", "slot",
        "config", "add-product", "display", "logging", "log-path", "update-path", "target-version", "preset",
        "profile", "leftovers", "msi", "drivers", "plan", "edition", "computer-name", "language", "collection", "office", "child-result", "progress-pipe",
    };

    private static readonly HashSet<string> FlagOptions = new(StringComparer.Ordinal)
    {
        "exact", "versions", "json", "all", "include-unknown", "include-suppressed", "silent", "interactive", "force",
        "include-versions", "ignore-unavailable", "ignore-versions", "continue-on-error", "background",
        "check", "apply", "remove-msi", "no-updates", "allow-unsigned", "yes", "relaunched", "wait-for-admin",
        "dry-run", "migrate-arch", "force-shutdown", "shared-licensing", "auto-activate", "pin-taskbar", "aggressive", "not-autounattend", "bypass-win11", "offline",
        "new-users", "setup-screen",
    };

    private static readonly Dictionary<string, string[]> AllowedOptions = new(StringComparer.Ordinal)
    {
        ["search"] = ["source", "exact", "limit", "json"],
        ["show"] = ["source", "versions", "json"],
        ["list"] = ["source", "query", "json"],
        ["updates"] = ["source", "include-unknown", "include-suppressed", "json"],
        ["install"] = ["source", "version", "scope", "silent", "interactive", "override", "force", "json"],
        ["upgrade"] = ["source", "all", "include-unknown", "silent", "json"],
        ["uninstall"] = ["source", "scope", "silent", "leftovers", "json"],
        ["source"] = ["provider", "name", "url", "allow-unsigned", "force", "json"],
        ["pkg-index"] = ["json"],
        ["offline"] = ["yes", "allow-unsigned", "phase", "relaunched", "json"],
        ["collection"] = ["silent", "allow-unsigned", "yes", "relaunched", "child-result", "wait-for-admin", "collection", "msi", "office", "offline", "json", "profile", "new-users", "setup-screen", "progress-pipe"],
        ["export"] = ["source", "include-versions"],
        ["import"] = ["ignore-unavailable", "ignore-versions"],
        ["doctor"] = ["json"],
        ["health"] = ["check", "json"],
        ["app"] = ["json"],
        ["bootstrap"] = ["force", "json"],
        ["error"] = [],
        ["apply"] = ["dry-run", "new-users", "json"],
        ["profile"] = ["json"],
        ["config"] = ["json"],
        ["logs"] = ["source", "level", "lines", "json"],
        ["schedule"] = ["interval", "background", "json"],
        ["self-update"] = ["check", "apply", "json"],
        ["backup"] = ["name", "slot", "json"],
        ["lan"] = ["to", "from", "out", "dir", "port", "pin", "json"],
        ["office"] = ["product", "arch", "channel", "lang", "exclude", "remove-msi", "no-updates", "out", "odt-url", "odt-sha256", "json",
            "config", "add-product", "version", "migrate-arch", "display", "force-shutdown", "pin-taskbar", "logging", "log-path",
            "shared-licensing", "auto-activate", "update-path", "target-version", "aggressive"],
        ["unattend"] = ["preset", "plan", "edition", "computer-name", "language", "bypass-win11",
            "out", "profile", "msi", "drivers", "not-autounattend", "json"],
        ["completion"] = [],
    };

    private static readonly string[] LogLevelValues = ["debug", "info", "warning", "error"];
    private static readonly string[] LogActions = ["list", "tail", "clear", "export"];
    private static readonly string[] SourceValues = ["winget", "msstore", "choco", "winps", "pwsh", "installer", "all"];
    private static readonly string[] SourceManagementValues = ["winget", "choco", "winps", "pwsh", "installer"];
    private static readonly string[] ScopeValues = ["user", "machine"];
    private static readonly string[] PhaseValues = ["first-logon"];
    private static readonly string[] BootstrapTargets = ["all", "winget", "msstore", "choco", "winps", "pwsh", "tools"];
    private static readonly string[] AppActions = ["status", "updates", "show"];
    private static readonly string[] OfflineActions = ["export", "install"];
    private static readonly string[] SourceActions = ["list", "add", "remove", "reset"];
    private static readonly string[] LocalBackupActions = ["push", "list", "status"];
    private static readonly string[] GistBackupActions = ["login", "logout", "push", "pull", "delete", "list", "status"];

    /// <summary>
    /// Palavras que o autocompletar sugere, tiradas das mesmas tabelas que validam a linha de comando.
    /// Chave: o verbo (ou <c>"backup local"</c>/<c>"backup gist"</c>).
    /// </summary>
    internal static IReadOnlyDictionary<string, string[]> CompletionWords() => new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["source"] = SourceActions,
        ["offline"] = OfflineActions,
        ["collection"] = ["apply", "export"],
        ["app"] = AppActions,
        ["logs"] = LogActions,
        ["config"] = ["list", "get", "set", "reset", "export", "import"],
        ["schedule"] = ["list", "enable", "disable", "status", "run"],
        ["backup"] = ["local", "gist"],
        ["backup local"] = LocalBackupActions,
        ["backup gist"] = GistBackupActions,
        ["lan"] = ["peers", "serve", "send", "pull"],
        ["office"] = ["install", "download", "export-xml", "odt", "uninstall"],
        ["office odt"] = ["status", "install"],
        ["unattend"] = ["presets", "plan", "generate", "validate"],
        ["profile"] = ["validate"],
        ["bootstrap"] = BootstrapTargets,
        ["completion"] = ["powershell"],
    };

    /// <summary>Valores sugeridos depois de uma opção. <c>logs --source</c> tem lista própria.</summary>
    internal static IReadOnlyDictionary<string, string[]> CompletionValues() => new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["--source"] = SourceValues,
        ["logs --source"] = [.. LogSources.Known],
        ["--provider"] = SourceManagementValues,
        ["--scope"] = ScopeValues,
        ["--phase"] = PhaseValues,
        ["--level"] = LogLevelValues,
        ["--arch"] = ["64", "32"],
        ["--display"] = ["none", "full"],
        ["--logging"] = ["standard", "off"],
        ["--preset"] = [.. UnattendPresets.All.Select(p => p.Id)],
        ["--edition"] = [.. UnattendCatalogs.Editions.Select(e => e.Id)],
    };

    internal static IReadOnlyDictionary<string, string[]> VerbOptions => AllowedOptions;

    internal static IReadOnlyDictionary<string, string> Aliases => VerbAliases;

    internal static IReadOnlyCollection<string> OptionsWithValue => ValueOptions;

    public static CliArguments Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        // 'install --version <v>' usa a mesma grafia: só é a versão do app quando nada além de --json acompanha.
        if (args.Any(token => token is "--version" or "-v") && args.All(token => token is "--version" or "-v" or "--json"))
        {
            var versionOptions = new Dictionary<string, string?>(StringComparer.Ordinal);
            if (args.Contains("--json"))
                versionOptions["json"] = null;

            return new CliArguments("version", null, [], versionOptions, ShowVersion: true);
        }

        var positionals = new List<string>();
        var options = new Dictionary<string, string?>(StringComparer.Ordinal);

        for (var i = 0; i < args.Count; i++)
        {
            var token = args[i];
            if (token is "-h" or "--help")
                return HelpFor(positionals, args, i);

            if (!token.StartsWith("--", StringComparison.Ordinal))
            {
                positionals.Add(token);
                continue;
            }

            var body = token[2..];
            string? inline = null;
            var equals = body.IndexOf('=', StringComparison.Ordinal);
            if (equals >= 0)
            {
                inline = body[(equals + 1)..];
                body = body[..equals];
            }

            if (body == "help")
                return HelpFor(positionals, args, i);

            if (body == "from-xml")
                throw new CliUsageException("a opção --from-xml foi removida: a importação de XML saiu do produto. Use --preset <nome> ou --plan <json>.");

            if (ValueOptions.Contains(body))
            {
                string value;
                if (inline is not null)
                {
                    value = inline;
                }
                else if (i + 1 < args.Count)
                {
                    value = args[++i];
                }
                else
                {
                    throw new CliUsageException($"a opção --{body} exige um valor.");
                }

                if (string.IsNullOrWhiteSpace(value))
                    throw new CliUsageException($"a opção --{body} não pode ficar vazia.");

                options[body] = value;
            }
            else if (FlagOptions.Contains(body))
            {
                if (inline is not null)
                    throw new CliUsageException($"a opção --{body} não recebe valor.");

                options[body] = null;
            }
            else
            {
                throw new CliUsageException($"opção desconhecida: --{body}.");
            }
        }

        if (positionals.Count == 0)
            throw new CliUsageException("informe um comando.");

        var verb = Canonical(positionals[0]);

        if (!AllowedOptions.TryGetValue(verb, out var allowed))
            throw new CliUsageException($"comando desconhecido: '{positionals[0]}'.");

        foreach (var name in options.Keys)
        {
            if (Array.IndexOf(allowed, name) < 0)
                throw new CliUsageException($"a opção --{name} não se aplica a '{verb}'.");
        }

        if (options.ContainsKey("silent") && options.ContainsKey("interactive"))
            throw new CliUsageException("use --silent ou --interactive, não os dois.");

        ValidateOptionValues(verb, options);

        var rest = positionals.Skip(1).ToList();
        string? subcommand = null;
        if (verb == "source")
        {
            if (rest.Count == 0)
                throw new CliUsageException("informe a ação de fonte: list, add, remove ou reset.");

            subcommand = rest[0];
            rest.RemoveAt(0);
            if (Array.IndexOf(SourceActions, subcommand) < 0)
                throw new CliUsageException($"ação de fonte desconhecida: '{subcommand}'.");

            if (subcommand is "add" or "remove" && !options.ContainsKey("name"))
                throw new CliUsageException($"'source {subcommand}' exige --name.");

            if (subcommand == "add" && !options.ContainsKey("url"))
                throw new CliUsageException("'source add' exige --url.");

            if (options.ContainsKey("allow-unsigned") && (subcommand != "add" || options.GetValueOrDefault("provider") != "installer"))
                throw new CliUsageException("--allow-unsigned só vale em 'source add --provider installer'.");
        }

        if (verb == "collection")
        {
            if (rest.Count == 0 || rest[0] is not ("apply" or "export"))
                throw new CliUsageException("informe a ação de coleção: apply ou export.");

            subcommand = rest[0];
            rest.RemoveAt(0);
            if (subcommand == "apply")
            {
                Exactly("collection apply", rest, 1, "<pasta>");
                if (options.ContainsKey("collection") || options.ContainsKey("msi") || options.ContainsKey("office") || options.ContainsKey("offline")
                    || options.ContainsKey("profile"))
                {
                    throw new CliUsageException("--collection, --msi, --office, --offline e --profile só valem em 'collection export'.");
                }
            }
            else
            {
                Exactly("collection export", rest, 1, "<pasta-destino>");
                if (!options.ContainsKey("collection") && !options.ContainsKey("profile"))
                    throw new CliUsageException("'collection export' exige --collection ou --profile.");
                if (options.ContainsKey("offline") && !options.ContainsKey("collection"))
                    throw new CliUsageException("--offline exige --collection.");
                if (!options.ContainsKey("msi"))
                    throw new CliUsageException("'collection export' exige --msi.");
                if (options.ContainsKey("allow-unsigned") || options.ContainsKey("yes") || options.ContainsKey("relaunched") || options.ContainsKey("child-result")
                    || options.ContainsKey("wait-for-admin")
                    || options.ContainsKey("new-users") || options.ContainsKey("setup-screen") || options.ContainsKey("progress-pipe"))
                {
                    throw new CliUsageException("--allow-unsigned, --yes, --relaunched, --child-result, --new-users, --setup-screen e --progress-pipe só valem em 'collection apply'.");
                }
            }
        }

        if (verb == "app")
        {
            if (rest.Count == 0 || Array.IndexOf(AppActions, rest[0]) < 0)
                throw new CliUsageException("informe a ação do aplicativo: status, updates ou show.");

            subcommand = rest[0];
            rest.RemoveAt(0);
            Exactly($"app {subcommand}", rest, 0, string.Empty);
        }

        if (verb == "offline")
        {
            if (rest.Count == 0 || Array.IndexOf(OfflineActions, rest[0]) < 0)
                throw new CliUsageException("informe a ação do pacote offline: export ou install.");

            subcommand = rest[0];
            rest.RemoveAt(0);
            if (subcommand == "install")
                Exactly("offline install", rest, 1, "<arquivo.zip|pasta>");
            else
                Exactly("offline export", rest, 2, "<colecao.ubundle> <saida.zip>");

            if (subcommand == "export" && (options.ContainsKey("yes") || options.ContainsKey("allow-unsigned") || options.ContainsKey("phase")))
                throw new CliUsageException("--yes, --allow-unsigned e --phase só valem em 'offline install'.");
        }

        if (verb == "logs")
        {
            if (rest.Count == 0)
                throw new CliUsageException("informe a ação de logs: list, tail, clear ou export.");

            subcommand = rest[0];
            rest.RemoveAt(0);
            if (Array.IndexOf(LogActions, subcommand) < 0)
                throw new CliUsageException($"ação de logs desconhecida: '{subcommand}'. Use list, tail, clear ou export.");

            if (subcommand == "export")
                Exactly("logs export", rest, 1, "<caminho.zip>");
            else
                Exactly($"logs {subcommand}", rest, 0, string.Empty);

            ValidateLogsAction(subcommand, options);
        }

        if (verb == "config")
        {
            if (rest.Count == 0)
                throw new CliUsageException("informe a ação de configuração: list, get, set, reset, export ou import.");

            subcommand = rest[0];
            rest.RemoveAt(0);
            switch (subcommand)
            {
                case "list":
                case "reset":
                    Exactly($"config {subcommand}", rest, 0, string.Empty);
                    break;
                case "get":
                    Exactly($"config {subcommand}", rest, 1, "<chave>");
                    break;
                case "set":
                    Exactly($"config {subcommand}", rest, 2, "<chave> <valor>");
                    break;
                case "export":
                case "import":
                    Exactly($"config {subcommand}", rest, 1, "<caminho>");
                    break;
                default:
                    throw new CliUsageException($"ação de configuração desconhecida: '{subcommand}'. Use list, get, set, reset, export ou import.");
            }
        }

        if (verb == "schedule")
        {
            if (rest.Count == 0)
                throw new CliUsageException("informe a ação de agendamento: list, enable, disable, status ou run.");

            subcommand = rest[0];
            rest.RemoveAt(0);
            switch (subcommand)
            {
                case "list":
                    Exactly("schedule list", rest, 0, string.Empty);
                    break;
                case "status":
                    if (rest.Count > 1)
                        throw new CliUsageException($"argumentos inesperados para 'schedule status': {string.Join(' ', rest.Skip(1))}.");

                    if (rest.Count == 1)
                        RequireMaintenanceTask(rest[0]);
                    break;
                case "enable":
                case "disable":
                case "run":
                    Exactly($"schedule {subcommand}", rest, 1, "<tarefa>");
                    RequireMaintenanceTask(rest[0]);
                    break;
                default:
                    throw new CliUsageException($"ação de agendamento desconhecida: '{subcommand}'. Use list, enable, disable, status ou run.");
            }

            if (options.ContainsKey("background") && subcommand != "run")
                throw new CliUsageException("--background só se aplica a 'schedule run'.");

            if (options.ContainsKey("interval") && subcommand != "enable")
                throw new CliUsageException("--interval só se aplica a 'schedule enable'.");

            if (options.TryGetValue("interval", out var interval)
                && (!int.TryParse(interval, NumberStyles.None, CultureInfo.InvariantCulture, out var hours) || hours is < 1 or > 720))
            {
                throw new CliUsageException("--interval deve ser um número de horas entre 1 e 720.");
            }
        }

        if (verb == "backup")
        {
            if (rest.Count < 2)
                throw new CliUsageException("informe o destino e a ação: backup local|gist <ação>.");

            var target = rest[0];
            var action = rest[1];
            rest.RemoveRange(0, 2);
            var actions = target switch
            {
                "local" => LocalBackupActions,
                "gist" => GistBackupActions,
                _ => throw new CliUsageException($"destino de backup desconhecido: '{target}'. Use local ou gist."),
            };
            if (Array.IndexOf(actions, action) < 0)
                throw new CliUsageException($"ação '{action}' indisponível para 'backup {target}'. Use {string.Join(", ", actions)}.");

            subcommand = $"{target} {action}";
            if (options.ContainsKey("name") && subcommand != "gist push")
                throw new CliUsageException("--name só se aplica a 'backup gist push'.");

            if (options.TryGetValue("slot", out var slot))
            {
                if (subcommand is not ("gist push" or "gist pull" or "gist delete"))
                    throw new CliUsageException("--slot só se aplica a 'backup gist push|pull|delete'.");
                if (slot is not ("1" or "2" or "3"))
                    throw new CliUsageException("--slot deve ser 1, 2 ou 3.");
                if (options.ContainsKey("name"))
                    throw new CliUsageException("use --name (novo backup) ou --slot (backup existente), não os dois.");
            }
            else if (subcommand is "gist pull" or "gist delete")
            {
                throw new CliUsageException($"'backup {subcommand}' exige --slot.");
            }

            if (rest.Count > 0)
                throw new CliUsageException($"argumentos inesperados para 'backup {subcommand}': {string.Join(' ', rest)}.");
        }

        if (verb == "lan")
        {
            if (rest.Count == 0)
                throw new CliUsageException("informe a ação de LAN: peers, serve, send ou pull.");

            subcommand = rest[0];
            rest.RemoveAt(0);
            switch (subcommand)
            {
                case "peers":
                case "serve":
                    Exactly($"lan {subcommand}", rest, 0, string.Empty);
                    break;
                case "send":
                    Exactly("lan send", rest, 1, "<arquivo|pasta>");
                    if (!options.ContainsKey("to"))
                        throw new CliUsageException("'lan send' exige --to <peer|ip>.");
                    break;
                case "pull":
                    Exactly("lan pull", rest, 1, "<arquivo|sha256>");
                    if (!options.ContainsKey("from"))
                        throw new CliUsageException("'lan pull' exige --from <peer|ip>.");
                    break;
                default:
                    throw new CliUsageException($"ação de LAN desconhecida: '{subcommand}'. Use peers, serve, send ou pull.");
            }

            RejectOptionOutside(options, "to", subcommand == "send", subcommand);
            RejectOptionOutside(options, "from", subcommand == "pull", subcommand);
            RejectOptionOutside(options, "out", subcommand == "pull", subcommand);
            RejectOptionOutside(options, "dir", subcommand == "serve", subcommand);
            RejectOptionOutside(options, "port", subcommand == "serve", subcommand);
            RejectOptionOutside(options, "pin", subcommand != "peers", subcommand);

            if (options.TryGetValue("port", out var port)
                && (!int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out var portNumber) || portNumber is < 1 or > 65535))
            {
                throw new CliUsageException("--port deve ser um número entre 1 e 65535.");
            }

            if (options.TryGetValue("pin", out var pin) && pin is { Length: < 4 or > 16 })
                throw new CliUsageException("--pin deve ter entre 4 e 16 caracteres.");
        }

        if (verb == "office")
        {
            if (rest.Count == 0)
                throw new CliUsageException("informe a ação do Office: install, download, export-xml, uninstall ou odt.");

            subcommand = rest[0];
            rest.RemoveAt(0);
            if (subcommand == "odt")
                subcommand = ParseOfficeOdt(rest, options);
            else if (subcommand == "uninstall")
                ValidateOfficeUninstall(rest, options);
            else if (subcommand is "install" or "download" or "export-xml")
                ValidateOfficeDeployment(subcommand, rest, options);
            else
                throw new CliUsageException($"ação do Office desconhecida: '{subcommand}'. Use install, download, export-xml, uninstall ou odt.");
        }

        if (verb == "unattend")
        {
            if (rest.Count == 0)
                throw new CliUsageException("informe a ação: unattend presets|plan|generate|bundle|validate.");

            subcommand = rest[0];
            rest.RemoveAt(0);
            ValidateUnattend(subcommand, rest, options);
        }

        if (verb == "profile")
        {
            if (rest.Count == 0 || rest[0] != "validate")
                throw new CliUsageException("informe a ação: profile validate <arquivo.json>.");

            subcommand = rest[0];
            rest.RemoveAt(0);
            Exactly("profile validate", rest, 1, "<arquivo.json>");
        }

        if (verb == "completion")
        {
            if (rest.Count == 0)
                throw new CliUsageException("informe o shell: completion powershell.");

            subcommand = rest[0];
            rest.RemoveAt(0);
            if (subcommand != "powershell")
                throw new CliUsageException($"shell não suportado: '{subcommand}'. Use powershell.");

            Exactly("completion powershell", rest, 0, string.Empty);
        }

        if (verb == "self-update" && options.ContainsKey("check") && options.ContainsKey("apply"))
            throw new CliUsageException("--check e --apply são mutuamente exclusivos.");

        // 'schedule', 'backup', 'lan' e 'config'/'logs' validam a aridade por ação acima.
        if (verb is not ("schedule" or "backup" or "lan" or "office" or "unattend" or "profile" or "completion"))
            ValidateArity(verb, rest, options);

        return new CliArguments(verb, subcommand, rest.AsReadOnly(), options);
    }

    private static void ValidateUnattend(string subcommand, List<string> rest, Dictionary<string, string?> options)
    {
        string[] planOptions = ["preset", "plan", "edition", "computer-name", "language", "bypass-win11"];
        string[] allowed = subcommand switch
        {
            "presets" => ["json"],
            "plan" or "generate" => [.. planOptions, "out", "not-autounattend", "json"],
            "validate" => ["json"],
            _ => throw new CliUsageException($"ação desconhecida: 'unattend {subcommand}'. Use presets, plan, generate ou validate."),
        };
        if (options.Keys.FirstOrDefault(key => !allowed.Contains(key)) is { } extra)
            throw new CliUsageException($"a opção --{extra} não se aplica a 'unattend {subcommand}'.");

        Exactly($"unattend {subcommand}", rest, subcommand == "validate" ? 1 : 0, "o arquivo XML");
        if (subcommand is "plan" or "generate"
            && !(planOptions.Take(2).Count(options.ContainsKey) == 1 && options.ContainsKey("out")))
        {
            throw new CliUsageException($"'unattend {subcommand}' exige --preset <nome> ou --plan <json> (apenas um) e --out <caminho>.");
        }
    }

    private static string ParseOfficeOdt(List<string> rest, Dictionary<string, string?> options)
    {
        if (rest.Count == 0 || rest[0] is not ("status" or "install"))
            throw new CliUsageException("informe a ação do ODT: office odt status|install.");

        var subcommand = $"odt {rest[0]}";
        rest.RemoveAt(0);
        Exactly($"office {subcommand}", rest, 0, string.Empty);
        if (options.Keys.FirstOrDefault(key => key != "json") is { } extra)
            throw new CliUsageException($"a opção --{extra} não se aplica a 'office {subcommand}'.");

        return subcommand;
    }

    private static void ValidateOfficeUninstall(List<string> rest, Dictionary<string, string?> options)
    {
        Exactly("office uninstall", rest, 0, string.Empty);
        if (options.Keys.FirstOrDefault(key => key is not ("aggressive" or "json")) is { } extra)
            throw new CliUsageException($"a opção --{extra} não se aplica a 'office uninstall'.");
    }

    private static void ValidateOfficeDeployment(string subcommand, List<string> rest, Dictionary<string, string?> options)
    {
        Exactly($"office {subcommand}", rest, 0, string.Empty);

        if (options.ContainsKey("aggressive"))
            throw new CliUsageException($"--aggressive não se aplica a 'office {subcommand}'.");

        if (options.ContainsKey("config"))
        {
            if (subcommand == "export-xml")
                throw new CliUsageException("--config não se aplica a 'office export-xml'.");

            // O XML pronto descreve tudo: misturá-lo com opções de plano seria ambíguo.
            if (options.Keys.FirstOrDefault(key => key is not ("config" or "out" or "odt-url" or "odt-sha256" or "json")) is { } extra)
                throw new CliUsageException($"--config não pode ser combinado com --{extra}.");
        }
        else if (!options.ContainsKey("product"))
        {
            throw new CliUsageException($"'office {subcommand}' exige --product <id> ou --config <arquivo.xml>.");
        }

        if (subcommand == "install" && options.ContainsKey("out"))
            throw new CliUsageException("--out não se aplica a 'office install'.");

        if (subcommand != "install" && !options.ContainsKey("out") && !options.ContainsKey("config"))
            throw new CliUsageException($"'office {subcommand}' exige --out.");

        if (subcommand == "export-xml" && (options.ContainsKey("odt-url") || options.ContainsKey("odt-sha256")))
            throw new CliUsageException("'office export-xml' não baixa o ODT: remova --odt-url e --odt-sha256.");

        if (options.TryGetValue("arch", out var arch))
            RequireOneOf("--arch", arch, ["64", "32"]);
        if (options.TryGetValue("display", out var display))
            RequireOneOf("--display", display?.ToLowerInvariant(), ["none", "full"]);
        if (options.TryGetValue("logging", out var logging))
            RequireOneOf("--logging", logging?.ToLowerInvariant(), ["standard", "off"]);
        if (options.ContainsKey("log-path") && !options.ContainsKey("logging"))
            throw new CliUsageException("--log-path exige --logging.");

        RequireList(options, "lang", OfficeCatalog.Languages, strict: false);
        RequireList(options, "exclude", OfficeCatalog.Apps, strict: true);
        RequireList(options, "add-product", [], strict: false);
    }

    /// <summary>Verbo canônico da linha de comando, ou <c>null</c> se o token não for um verbo conhecido.</summary>
    public static string? KnownVerb(string? token)
    {
        if (token is null)
            return null;

        var verb = Canonical(token);
        return AllowedOptions.ContainsKey(verb) ? verb : null;
    }

    private static string Canonical(string token) => VerbAliases.TryGetValue(token, out var canonical) ? canonical : token;

    /// <summary>Ajuda do verbo digitado antes de <c>--help</c>, ou logo depois; sem verbo conhecido, a ajuda geral.</summary>
    private static CliArguments HelpFor(List<string> positionals, IReadOnlyList<string> args, int helpIndex)
    {
        var token = positionals.Count > 0
            ? positionals[0]
            : args.Skip(helpIndex + 1).FirstOrDefault(candidate => KnownVerb(candidate) is not null);

        return KnownVerb(token) is { } verb ? CliArguments.Help with { Verb = verb } : CliArguments.Help;
    }

    /// <summary>Valida uma lista separada por vírgulas. <paramref name="strict"/> restringe aos valores conhecidos.</summary>
    private static void RequireList(Dictionary<string, string?> options, string name, IReadOnlyList<string> known, bool strict)
    {
        if (!options.TryGetValue(name, out var value))
            return;

        var items = SplitList(value!);
        if (items.Length == 0)
            throw new CliUsageException($"a opção --{name} não pode ficar vazia.");

        if (!strict)
            return;

        foreach (var item in items)
        {
            if (!known.Contains(item, StringComparer.OrdinalIgnoreCase))
                throw new CliUsageException($"valor inválido para --{name}: '{item}'. Valores aceitos: {string.Join(", ", known)}.");
        }
    }

    public static string[] SplitList(string value) =>
        value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static void RequireMaintenanceTask(string name)
    {
        if (!MaintenanceTaskNames.TryParse(name, out _))
        {
            throw new CliUsageException(
                $"tarefa desconhecida: '{name}'. Use {string.Join(", ", MaintenanceTaskNames.All.Select(MaintenanceTaskNames.Name))}.");
        }
    }

    private static void ValidateOptionValues(string verb, Dictionary<string, string?> options)
    {
        foreach (var name in new[] { "limit", "lines" })
        {
            if (options.TryGetValue(name, out var count)
                && (!int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed is < 1 or > MaxLimit))
            {
                throw new CliUsageException($"--{name} deve ser um número entre 1 e {MaxLimit}.");
            }
        }

        // --source de 'logs' nomeia um arquivo de log; nos demais verbos nomeia um provedor de pacotes.
        if (verb == "logs")
        {
            if (options.TryGetValue("source", out var logSource))
                RequireOneOf("--source", logSource, LogSources.Known);

            if (options.TryGetValue("level", out var level))
                RequireOneOf("--level", level, LogLevelValues);

            return;
        }

        if (options.TryGetValue("source", out var source))
            RequireOneOf("--source", source, SourceValues);

        if (options.TryGetValue("provider", out var provider))
            RequireOneOf("--provider", provider, SourceManagementValues);

        if (options.TryGetValue("scope", out var scope))
            RequireOneOf("--scope", scope, ScopeValues);

        if (options.TryGetValue("phase", out var phase))
            RequireOneOf("--phase", phase, PhaseValues);

        if (verb is "install" or "uninstall" && source is "all")
            throw new CliUsageException($"'{verb}' exige uma fonte específica: winget, msstore, choco, winps ou pwsh.");
    }

    private static void ValidateLogsAction(string action, Dictionary<string, string?> options)
    {
        if (action == "export" && (options.ContainsKey("source") || options.ContainsKey("level") || options.ContainsKey("lines")))
            throw new CliUsageException("'logs export' não aceita --source, --level nem --lines.");
    }

    private static void ValidateArity(string verb, List<string> rest, Dictionary<string, string?> options)
    {
        switch (verb)
        {
            case "search":
                Exactly(verb, rest, 1, "<consulta>");
                break;
            case "show":
                Exactly(verb, rest, 1, "<id>");
                break;
            case "install":
                Exactly(verb, rest, 1, "<id>");
                break;
            case "uninstall":
                Exactly(verb, rest, 1, "<id>");
                if (options.TryGetValue("leftovers", out var mode) && mode is not ("list" or "remove"))
                    throw new CliUsageException("--leftovers aceita 'list' ou 'remove'.");
                break;
            case "export":
                Exactly(verb, rest, 1, "<caminho>");
                break;
            case "import":
                Exactly(verb, rest, 1, "<caminho>");
                break;
            case "apply":
                Exactly(verb, rest, 1, "<perfil.json|pasta|gist>");
                break;
            case "error":
                Exactly(verb, rest, 1, "<código>");
                break;
            case "upgrade":
                if (rest.Count > 1)
                    throw new CliUsageException("'upgrade' aceita no máximo um <id>.");

                if (options.ContainsKey("all") && rest.Count == 1)
                    throw new CliUsageException("use <id> ou --all, não os dois.");

                if (!options.ContainsKey("all") && rest.Count == 0)
                    throw new CliUsageException("'upgrade' exige <id> ou --all.");

                if (rest.Count == 1 && options.TryGetValue("source", out var source) && source == "all")
                    throw new CliUsageException("'upgrade <id>' exige uma fonte específica: winget, msstore, choco, winps, pwsh ou installer.");
                break;
            case "pkg-index":
                Exactly(verb, rest, 1, "<pasta>");
                break;
            case "offline":
            case "collection":
            case "config":
            case "logs":
                // Aridade já validada por ação em Parse().
                break;
            case "bootstrap":
                if (rest.Count > 1)
                    throw new CliUsageException("'bootstrap' aceita no máximo um alvo.");

                if (rest.Count == 1 && Array.IndexOf(BootstrapTargets, rest[0]) < 0)
                    throw new CliUsageException($"alvo de bootstrap desconhecido: '{rest[0]}'. Use all, winget, msstore, choco, winps, pwsh ou tools.");
                break;
            default:
                if (rest.Count > 0)
                    throw new CliUsageException($"argumentos inesperados para '{verb}': {string.Join(' ', rest)}.");
                break;
        }
    }

    private static void RejectOptionOutside(Dictionary<string, string?> options, string option, bool applies, string action)
    {
        if (options.ContainsKey(option) && !applies)
            throw new CliUsageException($"--{option} não se aplica a 'lan {action}'.");
    }

    private static void Exactly(string verb, List<string> rest, int count, string placeholder)
    {
        if (rest.Count < count)
            throw new CliUsageException($"'{verb}' exige o argumento {placeholder}.");

        if (rest.Count > count)
            throw new CliUsageException($"argumentos inesperados para '{verb}': {string.Join(' ', rest.Skip(count))}.");
    }

    private static void RequireOneOf(string option, string? value, IEnumerable<string> allowed)
    {
        if (value is null || !allowed.Contains(value, StringComparer.Ordinal))
            throw new CliUsageException($"valor inválido para {option}: '{value}'. Valores aceitos: {string.Join(", ", allowed)}.");
    }
}
