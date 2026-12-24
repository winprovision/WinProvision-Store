using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Xml.Linq;

namespace WinProvision.Providers.Provisioning.Unattend;

[JsonSourceGenerationOptions(UseStringEnumConverter = true)]
[JsonSerializable(typeof(UnattendPlan))]
internal sealed partial class UnattendJsonContext : JsonSerializerContext;

/// <summary>
/// Cópia do plano dentro de <c>Extensions</c>. Nenhuma senha é gravada aqui: elas são relidas dos elementos
/// padrão do próprio XML. O hash detecta edição manual do arquivo.
/// </summary>
public static class UnattendPlanStore
{
    internal const string ElementName = "Plan";

    /// <summary>Ignora a indentação entre elementos, que o documento lido traz e o gerado não.</summary>
    internal static string Hash(XDocument documentWithoutPlan)
    {
        var copy = new XDocument(documentWithoutPlan);
        copy.DescendantNodes().OfType<XText>()
            .Where(text => string.IsNullOrWhiteSpace(text.Value) && text.Parent?.HasElements != false)
            .ToList()
            .ForEach(text => text.Remove());
        var canonical = UnattendXmlBuilder.Serialize(copy).ReplaceLineEndings("\n");
        return Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(canonical)));
    }

    internal static XElement ToElement(UnattendPlan plan, string hash) => new(
        UnattendXmlBuilder.Extensions + ElementName,
        new XAttribute("sha256", hash),
        JsonSerializer.Serialize(WithoutSecrets(plan), UnattendJsonContext.Default.UnattendPlan));

    private static UnattendPlan WithoutSecrets(UnattendPlan plan) => plan with
    {
        // A chave continua nos elementos padrão do XML, de onde a importação a relê.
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

    /// <summary>Sobrepõe o JSON salvo aos valores padrão, para que campos ausentes não virem <c>null</c>.</summary>
    public static UnattendPlan? FromJson(string json)
    {
        var defaults = JsonSerializer.SerializeToNode(new UnattendPlan(), UnattendJsonContext.Default.UnattendPlan)!.AsObject();
        if (JsonNode.Parse(json) is not JsonObject stored)
            return null;
        Overlay(defaults, stored);
        return defaults.Deserialize(UnattendJsonContext.Default.UnattendPlan);
    }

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
