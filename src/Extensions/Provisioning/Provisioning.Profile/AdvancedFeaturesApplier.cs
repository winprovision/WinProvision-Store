using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;
using WinProvision.Contracts.Operations;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Core.Storage;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>Variáveis de ambiente do usuário atual e da máquina.</summary>
public interface IEnvironmentStore
{
    string? Read(string name, EnvironmentScope scope);

    void SetUser(string name, string value);
}

public sealed class WindowsEnvironmentStore : IEnvironmentStore
{
    public string? Read(string name, EnvironmentScope scope) => Environment.GetEnvironmentVariable(name,
        scope == EnvironmentScope.Machine ? EnvironmentVariableTarget.Machine : EnvironmentVariableTarget.User);

    public void SetUser(string name, string value) =>
        Environment.SetEnvironmentVariable(name, value, EnvironmentVariableTarget.User);
}

/// <summary>Variáveis de ambiente, associações de arquivo (DISM) e unidades de rede (<c>net use</c>).</summary>
public sealed class AdvancedFeaturesApplier(
    IRegistryService registry,
    IProcessRunner processes,
    IElevationService elevation,
    IEnvironmentStore? environment = null,
    bool? elevatedSession = null)
{
    private const string MountPointsKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\MountPoints2\";
    private const int RebootRequired = 3010;

    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(5);

    private readonly IEnvironmentStore _environment = environment ?? new WindowsEnvironmentStore();
    private readonly bool _elevatedSession = elevatedSession ?? Environment.IsPrivilegedProcess;

    private static string System32(string relative) => Path.Combine(Environment.SystemDirectory, relative);

    public async Task<OperationResult> ApplyVariableAsync(EnvironmentVariableItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        var (name, value) = (item.Name!, item.Value!);
        // Já está como o perfil pede: não incomodar com o pedido de administrador.
        if (_environment.Read(name, item.Scope) == value)
            return OperationResult.Ok();

        if (item.Scope == EnvironmentScope.User)
        {
            return RegistryWrites.Guard("variável de ambiente", () =>
            {
                _environment.SetUser(name, value);
                return OperationResult.Ok();
            });
        }

        // Mesma API, num processo elevado. Nome e valor vão em base64 para não virarem código no script.
        var script = $"[Environment]::SetEnvironmentVariable({Decode(name)}, {Decode(value)}, 'Machine')";
        var run = await RunElevatedAsync(System32(@"WindowsPowerShell\v1.0\powershell.exe"),
            ["-NoProfile", "-NonInteractive", "-Command", "$ErrorActionPreference='Stop'; " + script], cancellationToken)
            .ConfigureAwait(false);
        return Result(run, "a variável do sistema não foi gravada.");

        static string Decode(string text) =>
            $"([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{Convert.ToBase64String(Encoding.UTF8.GetBytes(text))}')))";
    }

    /// <summary>
    /// Importa pelo método suportado (<c>DISM /Import-DefaultAppAssociations</c>). O Windows aplica as associações
    /// às contas de usuário criadas depois; as escolhas do usuário atual não são tocadas.
    /// </summary>
    public async Task<OperationResult> ApplyAssociationsAsync(
        IReadOnlyList<FileAssociationItem> items, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
            return OperationResult.Ok();

        var file = Path.Combine(Path.GetTempPath(), $"wp-associations-{Guid.NewGuid():N}.xml");
        try
        {
            await File.WriteAllTextAsync(file, DefaultAssociationsXml.Build(items), cancellationToken).ConfigureAwait(false);
            var run = await RunElevatedAsync(System32("dism.exe"),
                ["/Online", $"/Import-DefaultAppAssociations:{file}"], cancellationToken).ConfigureAwait(false);
            return Result(run, "o DISM não importou as associações.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return OperationResult.Fail(OperationErrorCode.Unknown, $"não foi possível preparar o XML de associações: {ex.Message}");
        }
        finally
        {
            if (File.Exists(file))
                File.Delete(file);
        }
    }

    /// <summary>Mapeia para o usuário atual, sem senha: o Windows usa as credenciais que já tiver.</summary>
    public async Task<OperationResult> ApplyDriveAsync(NetworkDriveItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        var letter = item.Letter!.ToUpperInvariant();
        var path = item.Path!.TrimEnd('\\');
        var net = System32("net.exe");

        var current = await processes.RunAsync(new(net, ["use", letter], Timeout: Timeout, CloseStandardInput: true),
            cancellationToken).ConfigureAwait(false);
        if (current.ExitCode == 0 && !current.TimedOut)
        {
            if (!current.StandardOutput.Split('\n').Any(line => line.TrimEnd().EndsWith(path, StringComparison.OrdinalIgnoreCase)))
                return Warning($"a letra {letter} já está em uso por outra conexão; nada foi alterado.");
        }
        else
        {
            var run = await processes.RunAsync(new(net,
                ["use", letter, path, item.Persistent ? "/persistent:yes" : "/persistent:no"],
                Timeout: Timeout, CloseStandardInput: true), cancellationToken).ConfigureAwait(false);
            if (run.ExitCode != 0 || run.TimedOut)
                return Result(run, "a unidade não foi mapeada (verifique o caminho e as credenciais salvas no Windows).");
        }

        if (!string.IsNullOrWhiteSpace(item.Label))
        {
            var label = RegistryWrites.Guard("rótulo da unidade", () =>
            {
                registry.SetString(RegistryWrites.Hive, MountPointsKey + path.Replace('\\', '#'), "_LabelFromReg", item.Label);
                return OperationResult.Ok();
            });
            if (!label.IsSuccess)
                return label;
        }

        return _elevatedSession
            ? Warning("mapeada na sessão de administrador; pode não aparecer no Explorador do usuário.")
            : OperationResult.Ok();
    }

    private async Task<ProcessRunResult?> RunElevatedAsync(
        string fileName, string[] arguments, CancellationToken cancellationToken)
    {
        var prepared = await elevation.PrepareAsync(fileName, arguments, cancellationToken).ConfigureAwait(false);
        return prepared.Value is not { } command
            ? null
            : await processes.RunAsync(new(command.FileName, command.Arguments, Timeout: Timeout, CloseStandardInput: true),
                cancellationToken).ConfigureAwait(false);
    }

    private static OperationResult Result(ProcessRunResult? run, string failure) => run switch
    {
        null => OperationResult.Fail(OperationErrorCode.ElevationRequired, "é preciso executar como administrador."),
        { TimedOut: false, ExitCode: 0 } => OperationResult.Ok(),
        { TimedOut: false, ExitCode: RebootRequired } => new(OperationStatus.NeedsReboot),
        _ => OperationResult.Fail(OperationErrorCode.ProcessNonZeroExit, failure, run.ExitCode),
    };

    private static OperationResult Warning(string message) => new(OperationStatus.PartialSuccess, Message: message);
}

/// <summary>Formato oficial de <c>DISM /Export-DefaultAppAssociations</c>.</summary>
public static class DefaultAssociationsXml
{
    public static string Build(IReadOnlyList<FileAssociationItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var root = new XElement("DefaultAssociations", items.Select(item => new XElement("Association",
            new XAttribute("Identifier", item.Extension!),
            new XAttribute("ProgId", item.ProgId!),
            new XAttribute("ApplicationName", string.IsNullOrWhiteSpace(item.ApplicationName) ? item.ProgId! : item.ApplicationName))));
        return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n" + root;
    }

    /// <summary>
    /// Lê um XML exportado. Só extensões entram no perfil; <c>Skipped</c> conta protocolos e linhas incompletas.
    /// Lança <see cref="XmlException"/> quando o arquivo não é esse XML.
    /// </summary>
    public static (List<FileAssociationItem> Items, int Skipped) Read(string path)
    {
        using var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var root = XDocument.Load(reader).Root;
        if (root?.Name.LocalName != "DefaultAssociations")
            throw new XmlException("DefaultAssociations");

        var items = new Dictionary<string, FileAssociationItem>(StringComparer.OrdinalIgnoreCase);
        var skipped = 0;
        foreach (var element in root.Elements("Association"))
        {
            // Sem normalizar: "http" é um protocolo, não a extensão ".http".
            var extension = ((string?)element.Attribute("Identifier"))?.ToLowerInvariant();
            var progId = (string?)element.Attribute("ProgId");
            if (!ProvisioningProfileValidator.IsExtension(extension) || string.IsNullOrWhiteSpace(progId))
                skipped++;
            else
                items[extension!] = new() { Extension = extension, ProgId = progId, ApplicationName = (string?)element.Attribute("ApplicationName") };
        }

        return ([.. items.Values], skipped);
    }
}
