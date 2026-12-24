using System.Runtime.InteropServices;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;
using WinProvision.Core.Process;
using WinProvision.Core.Storage;

namespace WinProvision.Platform.Leftovers;

/// <summary>Leitura do sistema usada pelo inventário; trocada nos testes.</summary>
public interface ILeftoverSystem
{
    /// <summary>Raízes onde uma pasta de programa pode estar.</summary>
    IReadOnlyList<string> Roots { get; }

    /// <summary>Raízes onde se procura a pasta de dados com o nome do programa.</summary>
    IReadOnlyList<string> DataRoots { get; }

    IReadOnlyList<string> ShortcutFolders { get; }

    /// <summary>Pasta de instalação registrada da única entrada com este nome e versão.</summary>
    string? FindInstallLocation(string name, string? version);

    /// <summary>Pastas de instalação de tudo que está registrado agora.</summary>
    IReadOnlyList<string> InstallLocations();

    IReadOnlyList<(string Name, string Command)> Services();
    Task<IReadOnlyList<(string Name, string Command)>> TasksAsync(CancellationToken cancellationToken);

    /// <summary>Envia arquivo ou pasta para a Lixeira.</summary>
    bool Recycle(string path);
}

public sealed partial class WindowsLeftoverSystem(IProcessRunner runner) : ILeftoverSystem
{
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    private static string Folder(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder);

    public IReadOnlyList<string> DataRoots =>
    [
        Folder(Environment.SpecialFolder.ApplicationData),
        Folder(Environment.SpecialFolder.LocalApplicationData),
        Folder(Environment.SpecialFolder.CommonApplicationData)
    ];

    public IReadOnlyList<string> Roots =>
    [
        .. DataRoots,
        Folder(Environment.SpecialFolder.ProgramFiles),
        Folder(Environment.SpecialFolder.ProgramFilesX86),
        Path.Combine(Folder(Environment.SpecialFolder.LocalApplicationData), "Programs")
    ];

    public IReadOnlyList<string> ShortcutFolders =>
    [
        Folder(Environment.SpecialFolder.DesktopDirectory),
        Folder(Environment.SpecialFolder.CommonDesktopDirectory),
        Folder(Environment.SpecialFolder.Programs),
        Folder(Environment.SpecialFolder.CommonPrograms)
    ];

    public string? FindInstallLocation(string name, string? version) =>
        ArpRegistryReader.FindUniqueId(name, version) is { } id ? ArpRegistryReader.GetLocationFromEncodedId(id) : null;

    public IReadOnlyList<string> InstallLocations()
    {
        var locations = new List<string>();
        foreach (var (hive, view) in new[]
        {
            (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32),
            (RegistryHive.CurrentUser, RegistryView.Registry64)
        })
        {
            using var root = RegistryKey.OpenBaseKey(hive, view).OpenSubKey(UninstallKey);
            foreach (var key in root?.GetSubKeyNames() ?? [])
            {
                using var entry = root!.OpenSubKey(key);
                if (entry?.GetValue("InstallLocation") is string location && location.Length > 0)
                    locations.Add(Environment.ExpandEnvironmentVariables(location));
            }
        }

        return locations;
    }

    public IReadOnlyList<(string Name, string Command)> Services()
    {
        var services = new List<(string, string)>();
        using var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
        foreach (var name in root?.GetSubKeyNames() ?? [])
        {
            try
            {
                using var key = root!.OpenSubKey(name);
                if (key?.GetValue("ImagePath") is string image)
                    services.Add((name, Environment.ExpandEnvironmentVariables(image)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // Serviço protegido: não é candidato.
            }
        }

        return services;
    }

    public async Task<IReadOnlyList<(string Name, string Command)>> TasksAsync(CancellationToken cancellationToken)
    {
        var run = await runner.RunAsync(new ProcessRunOptions(SystemTool("schtasks.exe"), ["/query", "/xml", "ONE"]),
            cancellationToken).ConfigureAwait(false);
        return run.ExitCode == 0 ? ParseTasks(run.StandardOutput) : [];
    }

    /// <summary>A saída de "schtasks /query /xml ONE" traz o nome de cada tarefa em um comentário antes dela.</summary>
    internal static IReadOnlyList<(string Name, string Command)> ParseTasks(string xml)
    {
        var tasks = new List<(string, string)>();
        try
        {
            var start = xml.IndexOf('<', StringComparison.Ordinal);
            var document = XDocument.Parse(start < 0 ? string.Empty : xml[start..]);
            string? name = null;
            foreach (var node in document.Root!.Nodes())
            {
                if (node is XComment comment)
                    name = comment.Value.Trim();
                else if (node is XElement task && name is not null)
                {
                    foreach (var command in task.Descendants().Where(item => item.Name.LocalName == "Command"))
                        tasks.Add((name, Environment.ExpandEnvironmentVariables(command.Value)));
                    name = null;
                }
            }
        }
        catch (XmlException)
        {
            return [];
        }

        return tasks;
    }

    public bool Recycle(string path) => SendToRecycleBin(path);

    /// <summary>Envia arquivo ou pasta para a Lixeira, sem perguntar.</summary>
    public static bool SendToRecycleBin(string path)
    {
        // A lista de origem termina com dois nulos.
        var from = Marshal.StringToHGlobalUni(path + "\0");
        try
        {
            var operation = new ShellFileOperation
            {
                Function = 3, // FO_DELETE
                From = from,
                // FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI
                Flags = 0x40 | 0x10 | 0x4 | 0x400
            };
            return SHFileOperation(ref operation) == 0 && operation.Aborted == 0 && !Path.Exists(path);
        }
        finally
        {
            Marshal.FreeHGlobal(from);
        }
    }

    internal static string SystemTool(string name) => Path.Combine(Folder(Environment.SpecialFolder.System), name);

    [StructLayout(LayoutKind.Sequential)]
    private struct ShellFileOperation
    {
        public nint Window;
        public uint Function;
        public nint From;
        public nint To;
        public ushort Flags;
        public int Aborted;
        public nint NameMappings;
        public nint ProgressTitle;
    }

    [DllImport("shell32.dll", EntryPoint = "SHFileOperationW")]
    private static extern int SHFileOperation(ref ShellFileOperation operation);
}
