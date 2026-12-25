// Adaptado de UniGetUI (MIT License) — Copyright (c) 2025 Martí Climent.
// Origem: UniGetUI.PackageEngine.PackageManagerClasses/Manager/Helpers/ArpRegistryHelper.cs
// Mudanças: instância injetável (sem estado estático), ambas as views do registro, cache com TTL de 30 s.
// Ver THIRD-PARTY-NOTICES.md.
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace WinProvision.Core.Storage;

/// <summary>
/// Registered uninstall commands and metadata read from an Add/Remove Programs (ARP) registry entry.
/// </summary>
public sealed record ArpUninstallInfo(
    string? UninstallString,
    string? QuietUninstallString,
    bool IsMachineWide,
    bool IsWindowsInstaller);

/// <summary>
/// Resolves install folders from the Add/Remove Programs (ARP) "Uninstall" keys (HKLM x64/x86 and HKCU x64/x86).
/// The index is built lazily and cached for a short TTL so repeated lookups stay cheap on CPU and disk.
/// </summary>
public sealed partial class ArpRegistryReader : IInstallScopeProbe, IInstallTechnologyProbe
{
    internal const long CacheTtlMs = 30_000;

    private const string UninstallSubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    private static readonly (RegistryHive Hive, RegistryView View)[] UninstallRoots =
    [
        (RegistryHive.LocalMachine, RegistryView.Registry64),
        (RegistryHive.LocalMachine, RegistryView.Registry32),
        (RegistryHive.CurrentUser, RegistryView.Registry64),
        (RegistryHive.CurrentUser, RegistryView.Registry32),
    ];

    private readonly Lock _lock = new();
    private readonly Func<long> _clock;
    private Dictionary<string, string>? _index; // normalized DisplayName -> install folder
    private long _indexBuiltAt = long.MinValue;

    public ArpRegistryReader()
        : this(() => Environment.TickCount64)
    {
    }

    internal ArpRegistryReader(Func<long> clockMs)
    {
        _clock = clockMs;
    }

    /// <summary>
    /// Resolves the install folder by matching candidate names against ARP display names.
    /// Exact normalized matches win; otherwise an ARP name that starts with the candidate is accepted (e.g. "7-Zip" vs "7-Zip 23.01").
    /// Returns null when no confident match with a resolvable folder exists.
    /// </summary>
    public string? ResolveByName(params string?[] candidateNames)
    {
        var index = GetIndex();
        if (index.Count == 0)
            return null;

        foreach (var name in candidateNames)
        {
            var target = Normalize(name);
            if (target.Length < 3)
                continue;

            if (index.TryGetValue(target, out var exact))
                return exact;

            // Reverse direction (package name starts with a shorter ARP name) is intentionally excluded:
            // it can match an unrelated app (e.g. "javascript-x" -> "Java").
            if (target.Length < 4)
                continue;

            foreach (var (key, location) in index)
            {
                if (key.StartsWith(target, StringComparison.Ordinal))
                    return location;
            }
        }

        return null;
    }

    public bool IsMachineWide(string packageId, string? displayName)
    {
        if (packageId.StartsWith(@"ARP\", StringComparison.OrdinalIgnoreCase))
            return packageId.StartsWith(@"ARP\Machine\", StringComparison.OrdinalIgnoreCase);

        return IsOnlyIn(displayName, DisplayNames(RegistryHive.LocalMachine), DisplayNames(RegistryHive.CurrentUser));
    }

    public bool IsCurrentUserOnly(string packageId, string? displayName)
    {
        if (packageId.StartsWith(@"ARP\", StringComparison.OrdinalIgnoreCase))
            return packageId.StartsWith(@"ARP\User\", StringComparison.OrdinalIgnoreCase);

        return IsOnlyIn(displayName, DisplayNames(RegistryHive.CurrentUser), DisplayNames(RegistryHive.LocalMachine));
    }

    /// <summary>
    /// True when the name is registered in the first list and not in the second. <c>winget list</c> may cut long names
    /// with "…", which is then matched as a prefix.
    /// </summary>
    internal static bool IsOnlyIn(string? displayName, IEnumerable<string> expected, IEnumerable<string> other)
    {
        var truncated = displayName?.EndsWith('…') == true;
        var target = Normalize(displayName);

        // Sem os símbolos, um nome curto ("fd", "C++") vira quase nada: só vale o texto exato.
        var isShort = target.Length < 3;
        if (isShort && (truncated || string.IsNullOrWhiteSpace(displayName)))
            return false;

        bool Matches(string name) => isShort
            ? string.Equals(name.Trim(), displayName!.Trim(), StringComparison.OrdinalIgnoreCase)
            : truncated
            ? Normalize(name).StartsWith(target, StringComparison.Ordinal)
            : Normalize(name) == target;

        return !other.Any(Matches) && expected.Any(Matches);
    }

    public bool IsNonMsiInstall(string? displayName, string? version) =>
        IsOnlyNonMsi(displayName, version, Entries());

    /// <summary>
    /// True quando há entrada com este nome e versão e nenhuma delas é do Windows Installer. Sem entrada, ou com
    /// qualquer uma do Windows Installer, a resposta é não. Nomes cortados com "…" valem como prefixo.
    /// </summary>
    internal static bool IsOnlyNonMsi(string? displayName, string? version,
        IEnumerable<(string Name, string? Version, bool Msi)> entries)
    {
        var truncated = displayName?.EndsWith('…') == true;
        var target = Normalize(displayName);
        if (target.Length < 3 || string.IsNullOrWhiteSpace(version))
            return false;

        var found = false;
        foreach (var entry in entries)
        {
            var name = Normalize(entry.Name);
            if (!(truncated ? name.StartsWith(target, StringComparison.Ordinal) : name == target)
                || !string.Equals(entry.Version, version, StringComparison.OrdinalIgnoreCase))
                continue;
            if (entry.Msi)
                return false;
            found = true;
        }

        return found;
    }

    // Inclui os SystemComponent: pacotes "burn" escondem ali o MSI de mesmo nome.
    private static List<(string Name, string? Version, bool Msi)> Entries()
    {
        var entries = new List<(string, string?, bool)>();
        foreach (var (hive, view) in UninstallRoots)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var root = baseKey.OpenSubKey(UninstallSubKey);
                foreach (var key in root?.GetSubKeyNames() ?? [])
                {
                    using var entry = root!.OpenSubKey(key);
                    if (entry?.GetValue("DisplayName") is string name)
                        entries.Add((name, entry.GetValue("DisplayVersion") as string,
                            entry.GetValue("WindowsInstaller") is int msi && msi == 1));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // Skip unreadable hives.
            }
        }

        return entries;
    }

    private static List<string> DisplayNames(RegistryHive hive)
    {
        var names = new List<string>();
        foreach (var (_, view) in UninstallRoots.Where(entry => entry.Hive == hive))
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var root = baseKey.OpenSubKey(UninstallSubKey);
                foreach (var name in root?.GetSubKeyNames() ?? [])
                {
                    using var entry = root!.OpenSubKey(name);
                    if (entry?.GetValue("DisplayName") is string displayName)
                        names.Add(displayName);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // Skip unreadable hives.
            }
        }

        return names;
    }

    /// <summary>
    /// Id <c>ARP\...</c> da única entrada com este nome (e versão, quando conhecida). Nulo se não houver
    /// exatamente uma: na dúvida, nada é desinstalado.
    /// </summary>
    public static string? FindUniqueId(string? displayName, string? version) =>
        SelectUnique(RegisteredEntries(), displayName, version);

    /// <summary>
    /// Como <see cref="FindUniqueId"/>, mas aceita também o nome com a versão no fim, que o Inno Setup grava por padrão
    /// ("LocalSend version 1.17.0" para "LocalSend"). Só para localizar o desinstalador.
    /// </summary>
    public static string? FindUninstallId(string? displayName, string? version)
    {
        var entries = RegisteredEntries();
        return SelectUnique(entries, displayName, version) ?? SelectUniqueVersioned(entries, displayName, version);
    }

    private static List<(string Id, string Name, string? Version)> RegisteredEntries()
    {
        var entries = new List<(string Id, string Name, string? Version)>();
        foreach (var (hive, view) in UninstallRoots)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var root = baseKey.OpenSubKey(UninstallSubKey);
                foreach (var key in root?.GetSubKeyNames() ?? [])
                {
                    using var entry = root!.OpenSubKey(key);
                    if (entry?.GetValue("DisplayName") is not string name || entry.GetValue("SystemComponent") is 1)
                        continue;

                    var scope = hive == RegistryHive.LocalMachine ? "Machine" : "User";
                    var bits = view == RegistryView.Registry32 ? "X86" : "X64";
                    entries.Add(($@"ARP\{scope}\{bits}\{key}", name, entry.GetValue("DisplayVersion") as string));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // Skip unreadable hives.
            }
        }

        return entries;
    }

    // "version" nos idiomas do Inno Setup, já sem os caracteres que Normalize descarta.
    private static readonly string[] VersionWords =
        ["", "v", "version", "verso", "versin", "versione", "versie", "verze", "verzia", "wersja"];

    internal static string? SelectUniqueVersioned(
        IEnumerable<(string Id, string Name, string? Version)> entries, string? displayName, string? version)
    {
        var target = Normalize(displayName);
        var suffix = Normalize(version);
        if (target.Length < 3 || suffix.Length == 0)
            return null;

        var candidates = entries.ToList();
        // Se o nome exato existe, a dúvida é outra (versão diferente ou duas cópias): não adivinha.
        if (candidates.Any(entry => Normalize(entry.Name) == target))
            return null;

        var versioned = candidates
            .Where(entry => string.Equals(entry.Version, version, StringComparison.OrdinalIgnoreCase))
            .Where(entry =>
            {
                var name = Normalize(entry.Name);
                return name.Length >= target.Length + suffix.Length
                    && name.StartsWith(target, StringComparison.Ordinal) && name.EndsWith(suffix, StringComparison.Ordinal)
                    && VersionWords.Contains(name[target.Length..^suffix.Length]);
            })
            .Select(entry => (entry.Id, displayName!, entry.Version));
        return SelectUnique(versioned, displayName, version);
    }

    internal static string? SelectUnique(
        IEnumerable<(string Id, string Name, string? Version)> entries, string? displayName, string? version)
    {
        var target = Normalize(displayName);
        if (target.Length < 3)
            return null;

        var matches = entries
            .Where(entry => Normalize(entry.Name) == target
                && (string.IsNullOrWhiteSpace(version) || string.IsNullOrWhiteSpace(entry.Version)
                    || string.Equals(entry.Version, version, StringComparison.OrdinalIgnoreCase)))
            // HKCU não é redirecionado: a mesma chave aparece nas duas vistas.
            .DistinctBy(entry => entry.Id.StartsWith(@"ARP\User\", StringComparison.Ordinal)
                ? "User" + entry.Id[(entry.Id.LastIndexOf('\\') + 1)..]
                : entry.Id, StringComparer.OrdinalIgnoreCase)
            .Take(2)
            .ToList();

        return matches.Count == 1 ? matches[0].Id : null;
    }

    /// <summary>
    /// Pastas de tudo que está registrado, obtidas como em <see cref="GetLocationFromEncodedId"/>: inclui as entradas que
    /// só indicam a pasta pelo ícone ou pelo desinstalador.
    /// </summary>
    public static IReadOnlyList<string> RegisteredLocations() =>
        [.. RegisteredEntries().Select(entry => GetLocationFromEncodedId(entry.Id)).OfType<string>()];

    /// <summary>
    /// Resolves the install folder for a WinGet LocalPC-style id: <c>ARP\Machine\X64\{key}</c>.
    /// </summary>
    public static string? GetLocationFromEncodedId(string packageId)
    {
        if (string.IsNullOrWhiteSpace(packageId))
            return null;

        var bits = packageId.Split('\\');
        if (bits.Length < 4)
            return null;

        var hive = bits[1] == "Machine" ? RegistryHive.LocalMachine : RegistryHive.CurrentUser;
        var view = bits[2] == "X86" ? RegistryView.Registry32 : RegistryView.Registry64;

        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var entry = baseKey.OpenSubKey(UninstallSubKey + "\\" + bits[3]);
            return entry is null ? null : ReadLocation(entry);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>
    /// Pasta atual de um pacote portátil do WinGet, gravada por ele no registro; nulo para os demais. Sem ela na
    /// atualização, o WinGet reinstala o portátil na pasta padrão e apaga a original.
    /// </summary>
    // Portado de UniGetUI WinGetPkgOperationHelper.FindPortableArpEntry — Copyright (c) 2025 Martí Climent — MIT License.
    public static string? FindPortableLocation(string packageId)
    {
        try
        {
            foreach (var hive in (RegistryHive[])[RegistryHive.CurrentUser, RegistryHive.LocalMachine])
            {
                using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
                using var uninstall = root.OpenSubKey(UninstallSubKey);
                foreach (var name in uninstall?.GetSubKeyNames() ?? [])
                {
                    using var entry = uninstall!.OpenSubKey(name);
                    if (entry?.GetValue("WinGetPackageIdentifier") is not string id
                        || !id.Equals(packageId, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (entry.GetValue("WinGetInstallerType") is not string type
                        || !type.Equals("portable", StringComparison.OrdinalIgnoreCase))
                        return null;
                    if (entry.GetValue("InstallLocation") is string { Length: > 0 } location)
                        return location;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
        }

        return null;
    }

    /// <summary>
    /// Reads the registered uninstall commands for a WinGet LocalPC-style id (<c>ARP\Machine|User\X64|X86\{key}</c>).
    /// Returns null when the id is invalid, the key does not exist, both uninstall strings are empty, or access fails.
    /// </summary>
    public static ArpUninstallInfo? TryReadUninstallInfo(string packageId)
    {
        if (string.IsNullOrWhiteSpace(packageId))
            return null;

        var bits = packageId.Split('\\');
        if (bits.Length < 4 || !bits[0].Equals("ARP", StringComparison.OrdinalIgnoreCase))
            return null;

        RegistryHive hive;
        bool isMachineWide;
        if (bits[1].Equals("Machine", StringComparison.OrdinalIgnoreCase))
        {
            hive = RegistryHive.LocalMachine;
            isMachineWide = true;
        }
        else if (bits[1].Equals("User", StringComparison.OrdinalIgnoreCase))
        {
            hive = RegistryHive.CurrentUser;
            isMachineWide = false;
        }
        else
        {
            return null;
        }

        RegistryView view;
        if (bits[2].Equals("X64", StringComparison.OrdinalIgnoreCase))
            view = RegistryView.Registry64;
        else if (bits[2].Equals("X86", StringComparison.OrdinalIgnoreCase))
            view = RegistryView.Registry32;
        else
            return null;

        var keyName = string.Join('\\', bits[3..]);
        if (string.IsNullOrWhiteSpace(keyName))
            return null;

        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var entry = baseKey.OpenSubKey(UninstallSubKey + "\\" + keyName);
            if (entry is null)
                return null;

            var uninstallString = ReadExpandedValue(entry, "UninstallString");
            var quietUninstallString = ReadExpandedValue(entry, "QuietUninstallString");
            if (uninstallString is null && quietUninstallString is null)
                return null;

            var isWindowsInstaller = entry.GetValue("WindowsInstaller") is int msi && msi == 1;
            return new ArpUninstallInfo(uninstallString, quietUninstallString, isMachineWide, isWindowsInstaller);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>
    /// Returns true when <c>SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App &lt;appId&gt;</c>
    /// exists in any of the four ARP registry views.
    /// </summary>
    public static bool IsSteamAppRegistered(string appId)
    {
        if (string.IsNullOrWhiteSpace(appId))
            return false;

        foreach (var ch in appId)
        {
            if (!char.IsAsciiDigit(ch))
                return false;
        }

        var subKey = $"{UninstallSubKey}\\Steam App {appId}";
        foreach (var (hive, view) in UninstallRoots)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var entry = baseKey.OpenSubKey(subKey);
                if (entry is not null)
                    return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // Skip unreadable hives.
            }
        }

        return false;
    }

    private static string? ReadExpandedValue(RegistryKey entry, string valueName)
    {
        if (entry.GetValue(valueName) is not string raw || string.IsNullOrWhiteSpace(raw))
            return null;

        var expanded = Environment.ExpandEnvironmentVariables(raw).Trim();
        return expanded.Length > 0 ? expanded : null;
    }

    private Dictionary<string, string> GetIndex()
    {
        lock (_lock)
        {
            var now = _clock();
            if (_index is null || now - _indexBuiltAt > CacheTtlMs)
            {
                _index = BuildIndex();
                _indexBuiltAt = now;
            }

            return _index;
        }
    }

    private static Dictionary<string, string> BuildIndex()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var (hive, view) in UninstallRoots)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var root = baseKey.OpenSubKey(UninstallSubKey);
                if (root is null)
                    continue;

                foreach (var name in root.GetSubKeyNames())
                {
                    try
                    {
                        using var entry = root.OpenSubKey(name);
                        if (entry?.GetValue("DisplayName") is not string displayName)
                            continue;
                        if (entry.GetValue("SystemComponent") is int systemComponent && systemComponent == 1)
                            continue;

                        var normalized = Normalize(displayName);
                        if (normalized.Length < 3 || map.ContainsKey(normalized))
                            continue;

                        var location = ReadLocation(entry);
                        if (location is not null)
                            map[normalized] = location;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                    {
                        // Skip unreadable entries.
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // Skip unreadable hives.
            }
        }

        return map;
    }

    /// <summary>
    /// Tries InstallLocation, then the folder of DisplayIcon, then the folder of the uninstaller.
    /// </summary>
    private static string? ReadLocation(RegistryKey entry)
    {
        // Registry values may contain unexpanded variables (e.g. %ProgramFiles%).
        if (entry.GetValue("InstallLocation") is string rawLocation && rawLocation.Length > 0)
        {
            var location = Environment
                .ExpandEnvironmentVariables(rawLocation)
                .Trim()
                .Trim('"')
                .TrimEnd('\\');
            if (location.Length > 0 && Directory.Exists(location))
                return location;
        }

        if (entry.GetValue("DisplayIcon") is string displayIcon && displayIcon.Length > 0)
        {
            var iconPath = Environment
                .ExpandEnvironmentVariables(displayIcon)
                .Split(',')[0]
                .Trim()
                .Trim('"');
            var dir = DirectoryOf(iconPath);
            // MSI cached icons live under C:\Windows\Installer; never treat a system folder as an install location.
            if (dir is not null && !IsSystemDirectory(dir))
                return dir;
        }

        if (entry.GetValue("UninstallString") is string uninstall && uninstall.Length > 0)
        {
            var exe = ExtractExecutable(Environment.ExpandEnvironmentVariables(uninstall));
            if (exe is not null && !Path.GetFileName(exe).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase))
            {
                var dir = DirectoryOf(exe);
                if (dir is not null && !IsSystemDirectory(dir))
                    return dir;
            }
        }

        return null;
    }

    private static string? DirectoryOf(string filePath)
    {
        try
        {
            var dir = Path.GetDirectoryName(filePath);
            return !string.IsNullOrEmpty(dir) && Directory.Exists(dir) ? dir : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    internal static string? ExtractExecutable(string command)
    {
        command = command.Trim();
        if (command.StartsWith('"'))
        {
            var end = command.IndexOf('"', 1);
            return end > 1 ? command[1..end] : null;
        }

        var idx = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return idx >= 0 ? command[..(idx + 4)] : command.Split(' ')[0];
    }

    private static bool IsSystemDirectory(string dir)
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return !string.IsNullOrEmpty(windows) && dir.StartsWith(windows, StringComparison.OrdinalIgnoreCase);
    }

    internal static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        value = ParentheticalRegex().Replace(value, " ");
        return NonAlphanumericRegex().Replace(value, string.Empty).ToLowerInvariant();
    }

    [GeneratedRegex(@"\([^)]*\)")]
    private static partial Regex ParentheticalRegex();

    [GeneratedRegex("[^a-zA-Z0-9]")]
    private static partial Regex NonAlphanumericRegex();
}
