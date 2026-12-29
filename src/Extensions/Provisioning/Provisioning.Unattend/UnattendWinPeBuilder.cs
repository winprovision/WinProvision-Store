using System.Globalization;
using System.Xml.Linq;

namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Opções extras para montagem do pass <c>windowsPE</c>.</summary>
internal sealed record UnattendWinPeBuildOptions(bool OmitWindowsPePass = false);

/// <summary>
/// Especialista responsável por montar os componentes do pass <c>windowsPE</c> conforme a
/// documentação oficial do Windows ADK: idioma/teclado, drivers PnP e <c>LabConfig</c> consolidado.
/// O disco nunca é particionado aqui: o Setup pergunta, e a mídia WinPE própria formata pelo <c>winpe-agent</c>.
/// </summary>
internal static class UnattendWinPeBuilder
{
    private static readonly XNamespace Ns = UnattendXmlBuilder.Ns;
    private static readonly XNamespace Wcm = UnattendXmlBuilder.Wcm;

    /// <summary><c>LabConfig</c> completo, em dois comandos para caber nos 259 caracteres de <c>Path</c>.</summary>
    internal static IReadOnlyList<string> ConsolidatedLabConfigCommand { get; } =
    [
        LabConfig("TPM", "SecureBoot", "RAM"),
        LabConfig("CPU", "Storage"),
    ];

    private static string LabConfig(params string[] checks) =>
        $"cmd.exe /c \"{string.Join(" & ", checks.Select(c => $"reg add HKLM\\SYSTEM\\Setup\\LabConfig /v Bypass{c}Check /t REG_DWORD /d 1 /f"))}\"";

    public static IReadOnlyList<XElement> Build(
        UnattendPlan plan,
        Func<string, object?[], XElement> componentFactory,
        UnattendWinPeBuildOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(componentFactory);

        if (options?.OmitWindowsPePass == true)
            return [];

        var disk = plan.DiskAndPe;
        var general = plan.General;
        var components = new List<XElement>();

        if (general.DisplayLanguage.Length > 0)
        {
            components.Add(componentFactory("Microsoft-Windows-International-Core-WinPE",
            [
                E("SetupUILanguage", E("UILanguage", general.DisplayLanguage)),
                general.Keyboards.Count > 0 ? E("InputLocale", string.Join(';', general.Keyboards)) : null,
                E("SystemLocale", general.DisplayLanguage),
                E("UILanguage", general.DisplayLanguage),
                E("UserLocale", general.DisplayLanguage),
            ]));
        }

        if (disk.DriverPaths.Count > 0)
        {
            components.Add(componentFactory("Microsoft-Windows-PnpCustomizationsWinPE",
            [
                E("DriverPaths", disk.DriverPaths.Select((path, index) =>
                    new XElement(Ns + "PathAndCredentials",
                        new XAttribute(Wcm + "action", "add"),
                        new XAttribute(Wcm + "keyValue", Invariant($"{index + 1}")),
                        E("Path", path)))),
            ]));
        }

        IReadOnlyList<string> commandsList = general.BypassWindows11Requirements
            ? ConsolidatedLabConfigCommand
            : [];

        var edition = UnattendCatalogs.Editions.FirstOrDefault(e => e.Id == general.Edition);
        var productKey = edition switch
        {
            { GenericKey.Length: > 0 } => Key(edition.GenericKey, "OnError"),
            _ when general.ProductKey.Length > 0 => Key(general.ProductKey.ToUpperInvariant(), "OnError"),
            { Id: UnattendCatalogs.FirmwareEdition } => E("ProductKey", E("WillShowUI", "Never")),
            _ => Key("00000-00000-00000-00000-00000", "Always"),
        };

        components.Add(componentFactory("Microsoft-Windows-Setup",
        [
            E("UserData", productKey, E("AcceptEula", "true")),
            E("UseConfigurationSet", general.UseDistributionShare ? "true" : "false"),
            Commands("RunSynchronous", "RunSynchronousCommand", "Path", commandsList),
        ]));

        return components;

        static XElement Key(string key, string ui) => E("ProductKey", E("Key", key), E("WillShowUI", ui));
    }

    private static XElement? Commands(string container, string item, string leaf, IReadOnlyList<string> commands) =>
        commands.Count == 0
            ? null
            : new XElement(Ns + container, commands.Select((command, index) => new XElement(Ns + item,
                new XAttribute(Wcm + "action", "add"),
                E("Order", index + 1),
                E(leaf, command))));

    private static XElement E(string name, params object?[] content) => new(Ns + name, content);

    private static string Invariant(FormattableString value) => value.ToString(CultureInfo.InvariantCulture);
}
