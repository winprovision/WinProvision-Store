using System.Text;

namespace WinProvision.Platform.Leftovers;

/// <summary>Inventário de sobras. Somente leitura (BLOCO-391).</summary>
public sealed class LeftoverScanner(ILeftoverSystem system, Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    private static readonly TimeSpan UninstallerPollInterval = TimeSpan.FromSeconds(1);
    private const int QuietPolls = 5;
    private const int MaxPolls = 60;

    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    private const long MaxShortcutBytes = 64 * 1024;

    /// <summary>Antes de desinstalar: depois, o registro já não diz onde o programa estava.</summary>
    public async Task<LeftoverSnapshot> CaptureAsync(string name, string? version, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var items = new List<Leftover>();
        var location = LeftoverRules.Normalize(system.FindInstallLocation(name, version));
        // Os outros programas, sem o próprio.
        var others = system.InstallLocations()
            .Where(other => !string.Equals(LeftoverRules.Normalize(other), location, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (location is not null && !LeftoverRules.IsOwnFolder(location, system.Roots, others))
            location = null;

        if (location is not null)
        {
            items.Add(new(LeftoverKind.Folder, location, true, "Pasta de instalação"));

            foreach (var shortcut in Shortcuts().Where(path => PointsTo(path, location)))
                items.Add(new(LeftoverKind.Shortcut, shortcut, true, "Atalho para a pasta do programa"));

            foreach (var service in system.Services().Where(item => RunsFrom(item.Command, location)))
                items.Add(new(LeftoverKind.Service, service.Name, true, "Serviço executado da pasta do programa"));

            var tasks = await system.TasksAsync(cancellationToken).ConfigureAwait(false);
            foreach (var task in tasks.Where(item => RunsFrom(item.Command, location)).DistinctBy(item => item.Name))
                items.Add(new(LeftoverKind.ScheduledTask, task.Name, true, "Tarefa que executa da pasta do programa"));
        }

        // Só o nome exato, e sempre como sugestão: pode guardar dados do usuário ou ser de outro programa.
        foreach (var root in system.DataRoots)
        {
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Trim().Length < 3)
                break;

            var folder = Path.Combine(root, name.Trim());
            if (Directory.Exists(folder) && LeftoverRules.IsOwnFolder(folder, system.Roots, others)
                && !items.Any(item => item.Target.Equals(folder, StringComparison.OrdinalIgnoreCase)))
                items.Add(new(LeftoverKind.Folder, folder, false, "Pasta de dados com o nome do programa"));
        }

        return new LeftoverSnapshot(name, location, items);
    }

    /// <summary>
    /// O Inno Setup e o NSIS seguem em uma cópia temporária depois que o processo original termina: o que ainda vai ser
    /// apagado pareceria sobra. Volta quando pastas e atalhos somem ou passam 5 segundos sem mudar; no máximo, 1 minuto.
    /// </summary>
    public async Task WaitForUninstallerAsync(LeftoverSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var last = Remaining(snapshot);
        for (int poll = 0, quiet = 0; last.Count > 0 && quiet < QuietPolls && poll < MaxPolls; poll++)
        {
            await _delay(UninstallerPollInterval, cancellationToken).ConfigureAwait(false);
            var current = Remaining(snapshot);
            quiet = current.SequenceEqual(last) ? quiet + 1 : 0;
            last = current;
        }
    }

    /// <summary>Pastas e atalhos que ainda existem, com a quantidade de arquivos da pasta do programa.</summary>
    private static List<(string Target, int Entries)> Remaining(LeftoverSnapshot snapshot) =>
        [.. snapshot.Items.Where(item => !item.NeedsAdministrator && !item.IsGone)
            .Select(item => (item.Target, item is { Kind: LeftoverKind.Folder, Certain: true } ? CountEntries(item.Target) : 0))];

    private static int CountEntries(string folder)
    {
        try
        {
            return Directory.EnumerateFileSystemEntries(folder, "*",
                new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }).Count();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A pasta sumiu durante a contagem.
            return -1;
        }
    }

    /// <summary>Depois de desinstalar: o que da foto continua existindo.</summary>
    public async Task<IReadOnlyList<Leftover>> ScanAsync(LeftoverSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var remaining = new List<Leftover>();
        foreach (var item in snapshot.Items)
        {
            if (await StillValidAsync(snapshot, item, cancellationToken).ConfigureAwait(false))
                remaining.Add(item);
        }

        return remaining;
    }

    /// <summary>
    /// Uma foto guardada só vale se o programa não está mais registrado: ele pode ter sido reinstalado, ou a desinstalação
    /// nem ter terminado. Sem pasta de instalação conhecida, só o término confirmado serve de prova.
    /// </summary>
    internal bool CanResume(PendingLeftover entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (system.FindInstallLocation(entry.Snapshot.Name, null) is not null)
            return false;

        // O nome não basta: o registrado pode trazer a versão ("LocalSend versão 1.19.1"), e a pasta diz se ele continua lá.
        // Ela passa de novo pelas mesmas regras da captura: o arquivo pode ter sido alterado fora do aplicativo.
        return entry.Snapshot.InstallLocation is { } location
            ? !system.IsRegisteredFolder(location) && LeftoverRules.IsOwnFolder(location, system.Roots, system.InstallLocations())
            : entry.Uninstalled;
    }

    /// <summary>Existe e continua sendo do pacote: repetido na hora de remover.</summary>
    internal async Task<bool> StillValidAsync(LeftoverSnapshot snapshot, Leftover item, CancellationToken cancellationToken)
    {
        var location = snapshot.InstallLocation;
        switch (item.Kind)
        {
            case LeftoverKind.Folder:
                return Directory.Exists(item.Target)
                    && !File.GetAttributes(item.Target).HasFlag(FileAttributes.ReparsePoint)
                    && LeftoverRules.IsOwnFolder(item.Target, system.Roots, system.InstallLocations());
            case LeftoverKind.Shortcut:
                return location is not null && File.Exists(item.Target) && PointsTo(item.Target, location);
            case LeftoverKind.Service:
                return location is not null && system.Services()
                    .Any(service => service.Name == item.Target && RunsFrom(service.Command, location));
            case LeftoverKind.ScheduledTask:
                return location is not null && (await system.TasksAsync(cancellationToken).ConfigureAwait(false))
                    .Any(task => task.Name == item.Target && RunsFrom(task.Command, location));
            default:
                return false;
        }
    }

    private IEnumerable<string> Shortcuts()
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 3 };
        return system.ShortcutFolders.Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*.lnk", options));
    }

    // O .lnk guarda o caminho do alvo em ANSI ou UTF-16: procurar os bytes dispensa COM.
    private static bool PointsTo(string shortcut, string location)
    {
        try
        {
            if (new FileInfo(shortcut).Length > MaxShortcutBytes)
                return false;

            var bytes = File.ReadAllBytes(shortcut);
            var prefix = location + "\\";
            return Encoding.Latin1.GetString(bytes).Contains(prefix, StringComparison.OrdinalIgnoreCase)
                || Encoding.Unicode.GetString(bytes).Contains(prefix, StringComparison.OrdinalIgnoreCase)
                || (bytes.Length > 1 && Encoding.Unicode.GetString(bytes, 1, bytes.Length - 1).Contains(prefix, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool RunsFrom(string command, string location) =>
        command.TrimStart(' ', '"').StartsWith(location + "\\", StringComparison.OrdinalIgnoreCase);
}
