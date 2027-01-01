using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using WinProvision.Contracts.Provisioning;

namespace WinProvision.Providers.Provisioning.Unattend;

[JsonSourceGenerationOptions(UseStringEnumConverter = true)]
[JsonSerializable(typeof(UnattendPlan))]
internal sealed partial class UnattendJsonContext : JsonSerializerContext;

/// <summary>Leitura e gravação do plano em JSON.</summary>
public static partial class UnattendPlanStore
{
    private static readonly (string Section, string Field)[] Removed =
    [
        ("Appearance", ""), ("AccountsAndNetwork", "DisableCoreIsolation"), ("System", "Tweaks"), ("System", "NumLock"),
        ("System", "CapsLock"), ("System", "ScrollLock"), ("System", "StickyKeys"), ("System", "StickyKeyFlags"),
        ("AppsAndScripts", "RemovedApps"), ("AppsAndScripts", "AppLockerPolicyXml"), ("AppsAndScripts", "ExtraComponents"),
    ];

    /// <summary>Ajuste que deixou a lista de <c>System.Tweaks</c> e virou um campo próprio do plano.</summary>
    private const string EncryptionTweak = "PreventDeviceEncryption";

    private static bool IsEncryptionTweak(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var id) && id == EncryptionTweak;

    /// <summary>
    /// Escolhas de um plano salvo que o arquivo de resposta já não leva. Campos com o valor padrão antigo não contam.
    /// </summary>
    public static IReadOnlyList<string> RemovedChoices(string json)
    {
        if (JsonNode.Parse(json) is not JsonObject stored)
            return [];

        var found = new List<string>();
        foreach (var (section, field) in Removed)
        {
            var node = field.Length == 0 ? stored[section] : (stored[section] as JsonObject)?[field];
            if ((section, field) == ("System", "Tweaks") && node is JsonArray tweaks ? !tweaks.All(IsEncryptionTweak) : IsChosen(node))
                found.Add(field.Length == 0 ? section : $"{section}.{field}");
        }

        if (stored["AccountsAndNetwork"]?["AutoLogon"] is JsonValue logon && logon.TryGetValue<string>(out var mode) && mode == "None")
            found.Add("AccountsAndNetwork.AutoLogon");
        if (stored["AppsAndScripts"]?["Scripts"] is JsonArray scripts && scripts.Any(script =>
                script?["Content"]?.ToString().Contains(ProvisioningMediaLayout.AnswerFileScriptMarker, StringComparison.Ordinal) == true))
        {
            found.Add("AppsAndScripts.Scripts (WinProvision)");
        }

        return found;
    }

    private static bool IsChosen(JsonNode? node) => node switch
    {
        JsonObject section => section.Any(p => IsChosen(p.Value)),
        JsonArray list => list.Count > 0,
        JsonValue value when value.TryGetValue<bool>(out var on) => on,
        JsonValue value when value.TryGetValue<string>(out var text) => text is not ("" or "Default" or "Box" or "HideHiddenAndSystem"),
        _ => false,
    };

    private static UnattendPlan WithoutSecrets(UnattendPlan plan) => plan with
    {
        General = plan.General with { ProductKey = "" },
        AccountsAndNetwork = plan.AccountsAndNetwork with
        {
            BuiltinAdministratorPassword = "",
            Accounts = [.. plan.AccountsAndNetwork.Accounts.Select(a => a with { Password = "" })],
            Wifi = plan.AccountsAndNetwork.Wifi with { Password = "", ProfileXml = "" },
        },
    };

    /// <summary>Plano legível para editar à mão, sem chave de produto nem senhas.</summary>
    public static string ToEditableJson(UnattendPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var context = new UnattendJsonContext(new JsonSerializerOptions(UnattendJsonContext.Default.Options) { WriteIndented = true });
        return JsonSerializer.Serialize(WithoutSecrets(plan), context.UnattendPlan);
    }

    /// <summary>Plano completo, <b>com</b> senhas e chave de produto: só para gravar cifrado.</summary>
    public static string ToFullJson(UnattendPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return JsonSerializer.Serialize(plan, UnattendJsonContext.Default.UnattendPlan);
    }

    /// <summary>Há algo que <see cref="ToEditableJson"/> deixa de fora.</summary>
    public static bool HasSecrets(UnattendPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var accounts = plan.AccountsAndNetwork;
        return plan.General.ProductKey.Length > 0 || accounts.BuiltinAdministratorPassword.Length > 0
            || accounts.Accounts.Any(a => a.Password.Length > 0)
            || accounts.Wifi.Password.Length > 0 || accounts.Wifi.ProfileXml.Length > 0;
    }

    /// <summary>
    /// Sobrepõe o JSON salvo aos valores padrão, para que campos ausentes não virem <c>null</c>. Campos que saíram do
    /// produto são ignorados.
    /// </summary>
    public static UnattendPlan? FromJson(string json)
    {
        var defaults = JsonSerializer.SerializeToNode(new UnattendPlan(), UnattendJsonContext.Default.UnattendPlan)!.AsObject();
        if (JsonNode.Parse(json) is not JsonObject stored)
            return null;
        // Com contas locais o logon automático agora é obrigatório: a opção antiga de desligá-lo quebraria a leitura.
        if (stored["AccountsAndNetwork"] is JsonObject accounts && accounts["AutoLogon"] is JsonValue logon
            && logon.TryGetValue<string>(out var mode) && mode == "None")
        {
            accounts.Remove("AutoLogon");
        }

        if (stored["System"] is JsonObject system && system["Tweaks"] is JsonArray chosen && chosen.Any(IsEncryptionTweak))
            system[EncryptionTweak] = true;

        Overlay(defaults, stored);
        return defaults.Deserialize(UnattendJsonContext.Default.UnattendPlan) is { } plan ? WithoutOldTrigger(plan) : null;
    }

    /// <summary>
    /// Um plano antigo guarda nos scripts o trecho que aplicava a pasta do App; hoje quem faz isso é a mídia WinPE.
    /// </summary>
    private static UnattendPlan WithoutOldTrigger(UnattendPlan plan) => plan with
    {
        AppsAndScripts = plan.AppsAndScripts with
        {
            Scripts =
            [
                .. plan.AppsAndScripts.Scripts
                    .Select(script => script.Content.Contains(ProvisioningMediaLayout.AnswerFileScriptMarker, StringComparison.Ordinal)
                        ? script with { Content = OldTrigger().Replace(script.Content.ReplaceLineEndings("\n"), "").Trim() }
                        : script)
                    .Where(script => script.Content.Length > 0),
            ],
        },
    };

    [GeneratedRegex(ProvisioningMediaLayout.AnswerFileScriptMarker + @"\n.*?Out-File -FilePath \$log[^\n]*;", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex OldTrigger();

    private static void Overlay(JsonObject target, JsonObject source)
    {
        foreach (var (name, value) in source)
        {
            if (value is JsonObject child && target[name] is JsonObject existing)
                Overlay(existing, child);
            else if (value is not null)
                target[name] = value.DeepClone();
        }
    }
}
