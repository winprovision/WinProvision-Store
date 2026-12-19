using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using WinProvision.Contracts.Operations;

namespace WinProvision.Providers.Provisioning.Office;

/// <summary>
/// Builds the ODT <c>configuration.xml</c>. Validates every value against a strict character set, so the generated XML
/// cannot be steered by profile content. Also loads a ready-made configuration file (<c>--config</c>).
/// </summary>
public static class OfficeConfigurationBuilder
{
    private const long MaxConfigurationBytes = 1024 * 1024;

    /// <param name="sourcePath">Folder of the offline cache (<c>Add/@SourcePath</c>). Null uses the plan's.</param>
    public static OperationResult<string> Build(OfficeDeploymentPlan plan, string? sourcePath = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (Validate(plan, sourcePath ??= plan.SourcePath) is { } error)
            return Invalid(error);

        var add = new XElement("Add",
            new XAttribute("OfficeClientEdition", plan.Architecture),
            new XAttribute("Channel", plan.Channel),
            Attribute("Version", plan.Version),
            Attribute("SourcePath", sourcePath),
            plan.MigrateArch ? new XAttribute("MigrateArch", "TRUE") : null,
            Product(plan.ProductId, plan.Languages, plan.ExcludedApps, plan.PidKey),
            plan.AdditionalProducts.Select(p => Product(p.ProductId, p.Languages ?? plan.Languages, p.ExcludedApps ?? [], p.PidKey)));

        var configuration = new XElement("Configuration",
            add,
            plan.ForceAppShutdown ? Property("FORCEAPPSHUTDOWN", "TRUE") : null,
            plan.SharedComputerLicensing ? Property("SharedComputerLicensing", "1") : null,
            plan.AutoActivate ? Property("AUTOACTIVATE", "1") : null,
            // Omitir equivale a TRUE no ODT: o valor vai sempre explícito.
            Property("PinIconsToTaskbar", plan.PinIconsToTaskbar ? "TRUE" : "FALSE"),
            new XElement("Updates",
                new XAttribute("Enabled", plan.UpdatesEnabled ? "TRUE" : "FALSE"),
                Attribute("UpdatePath", plan.UpdatePath),
                Attribute("TargetVersion", plan.UpdateTargetVersion),
                Attribute("Deadline", plan.UpdateDeadline)),
            plan.RemoveMsi
                ? new XElement("RemoveMSI", plan.IgnoredMsiProducts.Select(id => new XElement("IgnoreProduct", new XAttribute("ID", id))))
                : null,
            new XElement("Display", new XAttribute("Level", plan.DisplayLevel), new XAttribute("AcceptEULA", "TRUE")),
            plan.LoggingLevel is null
                ? null
                : new XElement("Logging", new XAttribute("Level", plan.LoggingLevel), Attribute("Path", plan.LoggingPath)));

        var document = new XDocument(new XDeclaration("1.0", "utf-8", null), configuration);
        return OperationResults.Ok(document.ToString(SaveOptions.None));
    }

    /// <summary>
    /// Lê um <c>configuration.xml</c> pronto: precisa existir, ser XML sem DTD e ter a raiz <c>Configuration</c>.
    /// Com <paramref name="sourcePath"/>, ele passa a ser a pasta de <c>Add</c> (download offline).
    /// </summary>
    public static OperationResult<string> Load(string path, string? sourcePath = null, bool requireSourcePath = false)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return Invalid($"Arquivo de configuração não encontrado: '{path}'.");

        XDocument document;
        try
        {
            if (new FileInfo(path).Length > MaxConfigurationBytes)
                return Invalid("O arquivo de configuração passa de 1 MB.");

            using var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            document = XDocument.Load(reader);
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            // A mensagem do XmlException cita posição e nomes, nunca o valor dos atributos (PIDKEY).
            return Invalid($"XML de configuração inválido: {ex.Message}");
        }

        if (document.Root is not { Name.LocalName: "Configuration" } root)
            return Invalid("A raiz do XML deve ser <Configuration>.");

        var add = root.Element("Add");
        if (sourcePath is not null || requireSourcePath)
        {
            if (add is null)
                return Invalid("O XML não tem <Add>: não há o que baixar.");
            if (sourcePath is not null)
                add.SetAttributeValue("SourcePath", sourcePath);
            if (string.IsNullOrWhiteSpace(add.Attribute("SourcePath")?.Value))
                return Invalid("Para baixar, informe --out ou Add/@SourcePath no XML.");
        }

        return OperationResults.Ok(document.ToString(SaveOptions.None));
    }

    /// <summary>Formato de uma chave de produto: cinco grupos de cinco letras ou dígitos.</summary>
    public static bool IsProductKey(string value) =>
        value.Split('-') is { Length: 5 } groups && groups.All(g => g.Length == 5 && g.All(char.IsAsciiLetterOrDigit));

    private static string? Validate(OfficeDeploymentPlan plan, string? sourcePath)
    {
        if (!IsToken(plan.Channel))
            return $"Canal inválido: '{plan.Channel}'.";
        if (plan.Architecture is not ("64" or "32"))
            return $"Arquitetura inválida: '{plan.Architecture}'. Use 64 ou 32.";
        if (plan.Languages.Count == 0)
            return "Ao menos um idioma é obrigatório.";

        var products = plan.AdditionalProducts
            .Prepend(new OfficeProduct(plan.ProductId, plan.Languages, plan.ExcludedApps, plan.PidKey))
            .ToList();
        foreach (var product in products)
        {
            if (!IsToken(product.ProductId))
                return $"ProductId inválido: '{product.ProductId}'.";
            if (product.Languages is { } languages)
            {
                if (languages.Count == 0)
                    return "Ao menos um idioma é obrigatório.";
                if (languages.FirstOrDefault(l => !IsLanguageTag(l)) is { } language)
                    return $"Idioma inválido: '{language}'.";
            }
            if (product.ExcludedApps?.FirstOrDefault(a => !IsToken(a)) is { } app)
                return $"Aplicativo excluído inválido: '{app}'.";
            if (product.PidKey is { } key && !IsProductKey(key))
                return "Chave de produto inválida: use o formato XXXXX-XXXXX-XXXXX-XXXXX-XXXXX.";
        }

        if (products.Select(p => p.ProductId).Distinct(StringComparer.OrdinalIgnoreCase).Count() != products.Count)
            return "O mesmo produto foi informado mais de uma vez.";
        if (plan.Version is { } version && !IsBuild(version))
            return $"Versão inválida: '{version}'. Use 16.0.x.y.";
        if (plan.UpdateTargetVersion is { } target && !IsBuild(target))
            return $"Versão alvo inválida: '{target}'. Use 16.0.x.y.";
        if (plan.UpdateDeadline is { } deadline
            && !DateTime.TryParseExact(deadline, "MM/dd/yyyy HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            return $"Prazo inválido: '{deadline}'. Use MM/dd/yyyy HH:mm.";
        if (plan.DisplayLevel is not ("None" or "Full"))
            return $"Nível de exibição inválido: '{plan.DisplayLevel}'. Use None ou Full.";
        if (plan.LoggingLevel is not (null or "Off" or "Standard"))
            return $"Nível de log inválido: '{plan.LoggingLevel}'. Use Off ou Standard.";
        if (plan.LoggingPath is not null && plan.LoggingLevel is null)
            return "A pasta de log exige o nível de log.";
        foreach (var path in new[] { sourcePath, plan.UpdatePath, plan.LoggingPath })
        {
            if (path is not null && !IsPath(path))
                return "Caminho inválido na configuração.";
        }

        return plan.IgnoredMsiProducts.FirstOrDefault(id => !IsToken(id)) is { } ignored
            ? $"Produto MSI inválido: '{ignored}'."
            : null;
    }

    private static XElement Product(string id, IReadOnlyList<string> languages, IReadOnlyList<string> excluded, string? pidKey) =>
        new("Product",
            new XAttribute("ID", id),
            Attribute("PIDKEY", pidKey?.ToUpperInvariant()),
            languages.Select(l => new XElement("Language", new XAttribute("ID", OfficeCatalog.Canonical(OfficeCatalog.Languages, l)))),
            excluded.Select(a => new XElement("ExcludeApp", new XAttribute("ID", OfficeCatalog.Canonical(OfficeCatalog.Apps, a)))));

    private static XAttribute? Attribute(string name, string? value) => value is null ? null : new XAttribute(name, value);

    private static XElement Property(string name, string value) =>
        new("Property", new XAttribute("Name", name), new XAttribute("Value", value));

    private static bool IsToken(string? value) =>
        !string.IsNullOrEmpty(value) && value.Length <= 64 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static bool IsLanguageTag(string? value) =>
        !string.IsNullOrEmpty(value) && value.Length <= 16 && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    private static bool IsBuild(string value) =>
        value.Split('.') is { Length: 4 } parts && parts.All(p => p.Length is > 0 and <= 6 && p.All(char.IsAsciiDigit));

    private static bool IsPath(string value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 260 && !value.Any(c => char.IsControl(c) || c is '"' or '<' or '>' or '|');

    private static OperationResult<string> Invalid(string message) =>
        OperationResults.Fail<string>(OperationErrorCode.InvalidArgument, message);
}
