using System.Globalization;
using System.Xml.Linq;

namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Opções extras para montagem do pass <c>windowsPE</c>.</summary>
internal sealed record UnattendWinPeBuildOptions(
    string? ExternalPeScriptFileName = null,
    bool ScriptStartedByImage = false,
    bool OmitWindowsPePass = false);

/// <summary>
/// Especialista responsável por montar os componentes do pass <c>windowsPE</c> conforme a
/// documentação oficial do Windows ADK: idioma/teclado, drivers PnP, <c>LabConfig</c> consolidado,
/// particionamento nativo (<c>DiskConfiguration</c> + <c>ImageInstall</c>) e execução de script PE.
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
        if (disk.PeMode is UnattendPeMode.GeneratedScript or UnattendPeMode.CustomScript)
        {
            // O startnet.cmd já chama o script: um comando aqui o faria rodar duas vezes, pois o wpeinit lê o answer file.
            if (options?.ScriptStartedByImage == true)
                return [];

            IReadOnlyList<string> commands;
            if (!string.IsNullOrWhiteSpace(options?.ExternalPeScriptFileName))
            {
                commands = [UnattendWinPeScriptBuilder.BuildExternalRunnerCommand(options.ExternalPeScriptFileName)];
            }
            else
            {
                var script = disk.PeMode == UnattendPeMode.CustomScript
                    ? UnattendWinPeScriptBuilder.SplitLines(disk.CustomPeScript)
                    : UnattendWinPeScriptBuilder.Build(plan);
                commands = UnattendWinPeScriptBuilder.ToRunCommands(script);
            }

            if (plan.General.BypassWindows11Requirements)
                commands = [.. ConsolidatedLabConfigCommand, .. commands];

            return [componentFactory("Microsoft-Windows-Setup",
                [Commands("RunSynchronous", "RunSynchronousCommand", "Path", commands)])];
        }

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

        XElement? diskConfiguration = null;
        XElement? imageInstall = null;
        if (disk.PeMode == UnattendPeMode.Native)
        {
            (diskConfiguration, var windowsPartitionId) = BuildDiskConfiguration(disk);
            imageInstall = BuildImageInstall(disk, windowsPartitionId);
        }

        components.Add(componentFactory("Microsoft-Windows-Setup",
        [
            diskConfiguration,
            imageInstall,
            E("UserData", productKey, E("AcceptEula", "true")),
            E("UseConfigurationSet", general.UseDistributionShare ? "true" : "false"),
            Commands("RunSynchronous", "RunSynchronousCommand", "Path", commandsList),
        ]));

        return components;

        static XElement Key(string key, string ui) => E("ProductKey", E("Key", key), E("WillShowUI", ui));
    }

    private static (XElement Configuration, int WindowsPartitionId) BuildDiskConfiguration(UnattendDiskSection disk)
    {
        var create = new List<XElement>();
        var modify = new List<XElement>();
        var recovery = disk.Recovery == UnattendRecoveryMode.Partition;
        int windowsPartitionId;

        if (disk.Layout == UnattendPartitionLayout.Mbr)
        {
            create.Add(CreatePartition(1, "Primary", disk.SystemPartitionMb));
            modify.Add(ModifyPartition(1, 1, active: true, format: "NTFS", label: "System"));

            if (recovery)
            {
                create.Add(CreatePartition(2, "Primary", disk.RecoveryPartitionMb));
                modify.Add(ModifyPartition(2, 2, format: "NTFS", label: "Recovery", typeId: "0x27"));
                create.Add(CreatePartition(3, "Primary", extend: true));
                modify.Add(ModifyPartition(3, 3, format: "NTFS", label: "Windows", letter: "C"));
                windowsPartitionId = 3;
            }
            else
            {
                create.Add(CreatePartition(2, "Primary", extend: true));
                modify.Add(ModifyPartition(2, 2, format: "NTFS", label: "Windows", letter: "C"));
                windowsPartitionId = 2;
            }
        }
        else
        {
            // Layout oficial Microsoft ADK para UEFI/GPT.
            var partitionId = 1;
            var modifyOrder = 1;
            if (recovery)
            {
                create.Add(CreatePartition(partitionId, "Primary", disk.RecoveryPartitionMb));
                modify.Add(ModifyPartition(modifyOrder++, partitionId, format: "NTFS", label: "Windows RE tools", typeId: "de94bba4-06d1-4d40-a16a-bfd50179d6ac"));
                partitionId++;
            }

            create.Add(CreatePartition(partitionId, "EFI", disk.SystemPartitionMb));
            modify.Add(ModifyPartition(modifyOrder++, partitionId, format: "FAT32", label: "System"));
            partitionId++;

            create.Add(CreatePartition(partitionId, "MSR", 16));
            partitionId++;

            create.Add(CreatePartition(partitionId, "Primary", extend: true));
            modify.Add(ModifyPartition(modifyOrder, partitionId, format: "NTFS", label: "Windows", letter: "C"));
            windowsPartitionId = partitionId;
        }

        var config = E("DiskConfiguration",
            E("WillShowUI", "OnError"),
            new XElement(Ns + "Disk",
                new XAttribute(Wcm + "action", "add"),
                E("DiskID", Invariant($"{disk.DiskIndex}")),
                E("WillWipeDisk", "true"),
                E("CreatePartitions", create),
                E("ModifyPartitions", modify)));

        return (config, windowsPartitionId);
    }

    private static XElement BuildImageInstall(UnattendDiskSection disk, int windowsPartitionId) =>
        E("ImageInstall",
            E("OSImage",
                E("InstallTo",
                    E("DiskID", Invariant($"{disk.DiskIndex}")),
                    E("PartitionID", Invariant($"{windowsPartitionId}"))),
                E("WillShowUI", "OnError"),
                disk.CompactOs ? E("Compact", "true") : null));

    private static XElement CreatePartition(int order, string type, int? sizeMb = null, bool extend = false) =>
        new(Ns + "CreatePartition",
            new XAttribute(Wcm + "action", "add"),
            E("Order", Invariant($"{order}")),
            sizeMb is not null ? E("Size", Invariant($"{sizeMb}")) : null,
            extend ? E("Extend", "true") : null,
            E("Type", type));

    private static XElement ModifyPartition(
        int order,
        int partitionId,
        bool? active = null,
        string? format = null,
        string? label = null,
        string? letter = null,
        string? typeId = null) =>
        new(Ns + "ModifyPartition",
            new XAttribute(Wcm + "action", "add"),
            E("Order", Invariant($"{order}")),
            E("PartitionID", Invariant($"{partitionId}")),
            active is true ? E("Active", "true") : null,
            format is not null ? E("Format", format) : null,
            label is not null ? E("Label", label) : null,
            letter is not null ? E("Letter", letter) : null,
            typeId is not null ? E("TypeID", typeId) : null);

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
