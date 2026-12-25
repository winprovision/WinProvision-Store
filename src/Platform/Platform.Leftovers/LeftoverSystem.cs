using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;
using WinProvision.Core.Process;
using WinProvision.Core.Storage;
using WinProvision.Core.WindowsApi;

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

    /// <summary>Algum programa registrado agora usa esta pasta, mesmo que só o ícone ou o desinstalador a indique.</summary>
    bool IsRegisteredFolder(string path);

    IReadOnlyList<(string Name, string Command)> Services();
    Task<IReadOnlyList<(string Name, string Command)>> TasksAsync(CancellationToken cancellationToken);

    /// <summary>Envia arquivo ou pasta para a Lixeira. Zero quando saiu; senão, o código do Windows.</summary>
    int Recycle(string path);

    LeftoverServiceState ServiceState(string name);

    /// <summary>O que segura o arquivo ou a pasta; nulo quando nada foi encontrado.</summary>
    Task<LeftoverLock?> FindLockAsync(string path, CancellationToken cancellationToken);
}

/// <param name="File">Primeiro arquivo preso; nulo quando só o programa é conhecido.</param>
public sealed record LeftoverLock(string? File, IReadOnlyList<string> Programs);

public enum LeftoverServiceState
{
    /// <summary>O Windows não deixou consultar.</summary>
    Unknown,
    Missing,
    Stopped,
    /// <summary>Em execução ou ainda parando.</summary>
    Running
}

public sealed partial class WindowsLeftoverSystem(IProcessRunner runner) : ILeftoverSystem
{
    private const int MaxLockedFiles = 16;
    private static readonly TimeSpan LockScanBudget = TimeSpan.FromSeconds(2);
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
        ArpRegistryReader.FindUninstallId(name, version) is { } id ? ArpRegistryReader.GetLocationFromEncodedId(id) : null;

    public bool IsRegisteredFolder(string path) =>
        LeftoverRules.Normalize(path) is { } folder && ArpRegistryReader.RegisteredLocations()
            .Any(location => folder.Equals(LeftoverRules.Normalize(location), StringComparison.OrdinalIgnoreCase));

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

    public int Recycle(string path) => RecycleCode(path);

    /// <summary>Envia arquivo ou pasta para a Lixeira, sem perguntar.</summary>
    public static bool SendToRecycleBin(string path) => RecycleCode(path) == 0;

    internal static int RecycleCode(string path)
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
            var code = SHFileOperation(ref operation);
            // A função pode devolver zero sem ter concluído.
            return code == 0 && (operation.Aborted != 0 || Path.Exists(path)) ? LeftoverErrors.Interrupted : code;
        }
        finally
        {
            Marshal.FreeHGlobal(from);
        }
    }

    public LeftoverServiceState ServiceState(string name)
    {
        const uint connect = 0x1, queryStatus = 0x4, stopped = 1;
        var manager = OpenSCManager(0, 0, connect);
        if (manager == 0)
            return LeftoverServiceState.Unknown;

        try
        {
            var service = OpenService(manager, name, queryStatus);
            if (service == 0)
                return Marshal.GetLastPInvokeError() == LeftoverErrors.ServiceMissing
                    ? LeftoverServiceState.Missing : LeftoverServiceState.Unknown;

            try
            {
                return !QueryServiceStatus(service, out var status) ? LeftoverServiceState.Unknown
                    : status.CurrentState == stopped ? LeftoverServiceState.Stopped : LeftoverServiceState.Running;
            }
            finally
            {
                CloseServiceHandle(service);
            }
        }
        finally
        {
            CloseServiceHandle(manager);
        }
    }

    public async Task<LeftoverLock?> FindLockAsync(string path, CancellationToken cancellationToken)
    {
        var locked = LockedFiles(path);
        var holders = (await new RestartManagerLockDetector().DetectAsync(locked, cancellationToken).ConfigureAwait(false)).Value ?? [];
        // Programa em execução não prende o arquivo para leitura: a busca por .exe e .dll o encontra.
        var running = await LockingProcessFinder.FindInFolderAsync(path, cancellationToken).ConfigureAwait(false);
        var programs = holders.Concat(running).Select(process => process.DisplayName)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return locked.Count == 0 && programs.Count == 0 ? null : new LeftoverLock(locked.FirstOrDefault(), programs);
    }

    /// <summary>Arquivos de qualquer tipo que outro programa mantém abertos. Só tenta abrir para leitura; nada é alterado.</summary>
    private static List<string> LockedFiles(string path)
    {
        const int sharingViolation = unchecked((int)0x80070020), lockViolation = unchecked((int)0x80070021);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            // Abrir um arquivo só da nuvem o baixaria.
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Offline
        };
        var locked = new List<string>();
        var clock = Stopwatch.StartNew();
        try
        {
            foreach (var file in Directory.Exists(path) ? Directory.EnumerateFiles(path, "*", options) : [path])
            {
                if (locked.Count == MaxLockedFiles || clock.Elapsed > LockScanBudget)
                    break;

                try
                {
                    using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
                }
                catch (IOException ex) when (ex.HResult is sharingViolation or lockViolation)
                {
                    locked.Add(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Sumiu ou não deixa ler: não prova que está em uso.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A pasta mudou durante a leitura: vale o que já foi encontrado.
        }

        return locked;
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

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
    }

    [DllImport("advapi32.dll", EntryPoint = "OpenSCManagerW", SetLastError = true)]
    private static extern nint OpenSCManager(nint machine, nint database, uint access);

    [DllImport("advapi32.dll", EntryPoint = "OpenServiceW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint OpenService(nint manager, string name, uint access);

    [DllImport("advapi32.dll")]
    private static extern bool QueryServiceStatus(nint service, out ServiceStatus status);

    [DllImport("advapi32.dll")]
    private static extern bool CloseServiceHandle(nint handle);
}
