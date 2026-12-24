using System.Text;
using System.Text.RegularExpressions;

namespace WinProvision.Core.Storage;

/// <summary>Classifies a local ARP uninstallation strategy.</summary>
public enum LocalUninstallKind
{
    Unknown,
    Steam,
    Msiexec,
    InnoSetup,
    QuietString,
    Squirrel,
    InstallShield,
    Nsis,
    Wise
}

/// <summary>Deterministic, shell-free plan for removing a locally registered ARP package.</summary>
public sealed record LocalUninstallPlan(
    LocalUninstallKind Kind,
    string Executable,
    IReadOnlyList<string> Arguments,
    bool RequiresElevation,
    string? SteamAppId = null);

/// <summary>
/// Pure planner that turns ARP uninstall registry strings into safe executable + argument plans without <c>cmd.exe /c</c>.
/// </summary>
public static partial class LocalUninstallPlanner
{
    /// <summary>
    /// Splits a Windows uninstall command line into executable and arguments while respecting double quotes and spaces
    /// in unquoted paths ending in <c>.exe</c> (for example <c>C:\Program Files (x86)\App\unins000.exe /SILENT</c>).
    /// </summary>
    public static bool TrySplitCommandLine(string? commandLine, out string executable, out List<string> arguments)
    {
        executable = string.Empty;
        arguments = [];

        if (string.IsNullOrWhiteSpace(commandLine))
            return false;

        var trimmed = commandLine.Trim();
        string rest;

        if (trimmed[0] == '"')
        {
            var closeQuote = trimmed.IndexOf('"', 1);
            if (closeQuote <= 1)
                return false;

            executable = trimmed[1..closeQuote].Trim();
            rest = trimmed[(closeQuote + 1)..];
        }
        else
        {
            var exeEnd = FindUnquotedExeEnd(trimmed);
            if (exeEnd > 0)
            {
                executable = trimmed[..exeEnd].Trim();
                rest = trimmed[exeEnd..];
            }
            else
            {
                var wsIndex = FindFirstWhitespace(trimmed);
                if (wsIndex < 0)
                {
                    executable = trimmed;
                    rest = string.Empty;
                }
                else
                {
                    executable = trimmed[..wsIndex];
                    rest = trimmed[wsIndex..];
                }
            }
        }

        if (string.IsNullOrWhiteSpace(executable))
            return false;

        arguments = SplitArguments(rest);
        return true;
    }

    /// <summary>
    /// Computes an uninstall plan from ARP registry values. Returns null when no reliable strategy is recognized.
    /// </summary>
    /// <param name="info">Comandos registrados no ARP.</param>
    /// <param name="silent">Acrescentar os parâmetros silenciosos da tecnologia reconhecida.</param>
    /// <param name="isNsis">Confirma a assinatura do executável: "uninstall.exe" sozinho não prova que é NSIS.</param>
    public static LocalUninstallPlan? TryPlan(ArpUninstallInfo info, bool silent, Func<string, bool>? isNsis = null)
    {
        ArgumentNullException.ThrowIfNull(info);

        // 1. Steam
        if (TryPlanSteam(info.UninstallString) is { } steamPlan)
            return steamPlan;
        if (TryPlanSteam(info.QuietUninstallString) is { } quietSteamPlan)
            return quietSteamPlan;

        // 2. Msiexec
        if (TryPlanMsiexec(info.UninstallString, info, silent) is { } msiPlan)
            return msiPlan;
        if (TryPlanMsiexec(info.QuietUninstallString, info, silent) is { } quietMsiPlan)
            return quietMsiPlan;

        // 3. QuietUninstallString (non-Steam, non-Msiexec)
        if (silent
            && TrySplitCommandLine(info.QuietUninstallString, out var quietExe, out var quietArgs)
            && !IsExecutableNamed(quietExe, "steam.exe")
            && !IsExecutableNamed(quietExe, "msiexec.exe"))
        {
            return new LocalUninstallPlan(
                LocalUninstallKind.QuietString,
                quietExe,
                quietArgs,
                RequiresElevation: info.IsMachineWide);
        }

        // 4. Inno Setup
        if (TrySplitCommandLine(info.UninstallString, out var innoExe, out var innoArgs)
            && InnoUninstallerRegex().IsMatch(SafeFileName(innoExe)))
        {
            if (silent)
            {
                AddFlagIfMissing(innoArgs, "/VERYSILENT");
                AddFlagIfMissing(innoArgs, "/SUPPRESSMSGBOXES");
                AddFlagIfMissing(innoArgs, "/NORESTART");
            }

            return new LocalUninstallPlan(
                LocalUninstallKind.InnoSetup,
                innoExe,
                innoArgs,
                RequiresElevation: info.IsMachineWide);
        }

        // 5. Demais tecnologias (regras do UninstallerEngineService do WinProvision legado, MIT).
        // Nunca misturar parâmetros de motores diferentes; desconhecido fica sem plano.
        if (!TrySplitCommandLine(info.UninstallString, out var exe, out var args))
            return null;

        var file = SafeFileName(exe);
        LocalUninstallPlan Plan(LocalUninstallKind kind) => new(kind, exe, args, RequiresElevation: info.IsMachineWide);

        if (file.Equals("Update.exe", StringComparison.OrdinalIgnoreCase)
            && args.Any(arg => arg.StartsWith("--uninstall", StringComparison.OrdinalIgnoreCase)))
        {
            if (silent)
                AddFlagIfMissing(args, "-s");
            return Plan(LocalUninstallKind.Squirrel);
        }

        if (info.UninstallString!.Contains("InstallShield Installation Information", StringComparison.OrdinalIgnoreCase))
        {
            if (silent)
            {
                AddFlagIfMissing(args, "/s");
                AddFlagIfMissing(args, "/sms");
            }

            return Plan(LocalUninstallKind.InstallShield);
        }

        if (file.Equals("unwise.exe", StringComparison.OrdinalIgnoreCase)
            || file.Equals("unwise32.exe", StringComparison.OrdinalIgnoreCase))
        {
            // O Wise espera os parâmetros antes do arquivo de log.
            if (silent && !args.Contains("/S", StringComparer.OrdinalIgnoreCase))
                args.Insert(0, "/S");
            return Plan(LocalUninstallKind.Wise);
        }

        if (file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && isNsis?.Invoke(exe) == true)
        {
            if (silent)
                AddFlagIfMissing(args, "/S");
            return Plan(LocalUninstallKind.Nsis);
        }

        return null;
    }

    private static LocalUninstallPlan? TryPlanSteam(string? commandLine)
    {
        if (!TrySplitCommandLine(commandLine, out var exe, out var args))
            return null;

        if (!IsExecutableNamed(exe, "steam.exe"))
            return null;

        var joined = string.Join(' ', args).Trim();
        var match = SteamUninstallArgsRegex().Match(joined);
        if (!match.Success)
            return null;

        var idText = match.Groups[1].Value;
        if (!uint.TryParse(idText, out var parsed) || parsed == 0)
            return null;

        return new LocalUninstallPlan(
            LocalUninstallKind.Steam,
            exe,
            args,
            RequiresElevation: false,
            SteamAppId: idText);
    }

    private static LocalUninstallPlan? TryPlanMsiexec(string? commandLine, ArpUninstallInfo info, bool silent)
    {
        if (!TrySplitCommandLine(commandLine, out var exe, out var args))
            return null;

        var isMsiExe = IsExecutableNamed(exe, "msiexec.exe");
        var hasGuidArg = args.Any(arg => GuidRegex().IsMatch(arg));
        if (!isMsiExe && !(info.IsWindowsInstaller && hasGuidArg))
            return null;

        var normalized = new List<string>(args.Count + 2);
        var hasNoRestart = false;

        foreach (var rawArg in args)
        {
            var arg = rawArg.Trim();
            if (arg.Length == 0)
                continue;

            if (IsConflictingMsiUiFlag(arg))
                continue;

            if (arg.Equals("/norestart", StringComparison.OrdinalIgnoreCase)
                || arg.Equals("-norestart", StringComparison.OrdinalIgnoreCase))
            {
                if (!hasNoRestart)
                {
                    normalized.Add("/norestart");
                    hasNoRestart = true;
                }

                continue;
            }

            if (arg.Equals("/I", StringComparison.OrdinalIgnoreCase)
                || arg.Equals("-I", StringComparison.OrdinalIgnoreCase))
            {
                normalized.Add("/X");
                continue;
            }

            if (arg.Length > 2
                && (arg[0] is '/' or '-')
                && (arg[1] is 'I' or 'i')
                && arg[2] == '{')
            {
                normalized.Add("/X" + arg[2..]);
                continue;
            }

            normalized.Add(arg);
        }

        normalized.Add(silent ? "/qn" : "/passive");
        if (!hasNoRestart)
            normalized.Add("/norestart");

        return new LocalUninstallPlan(
            LocalUninstallKind.Msiexec,
            exe,
            normalized,
            RequiresElevation: info.IsMachineWide);
    }

    private static bool IsConflictingMsiUiFlag(string arg) =>
        ConflictingMsiUiFlagRegex().IsMatch(arg);

    private static void AddFlagIfMissing(List<string> args, string flag)
    {
        if (!args.Any(existing => existing.Equals(flag, StringComparison.OrdinalIgnoreCase)))
            args.Add(flag);
    }

    private static bool IsExecutableNamed(string path, string fileName) =>
        SafeFileName(path).Equals(fileName, StringComparison.OrdinalIgnoreCase);

    private static string SafeFileName(string path)
    {
        var lastSlash = Math.Max(path.LastIndexOf('\\'), path.LastIndexOf('/'));
        return lastSlash >= 0 ? path[(lastSlash + 1)..] : path;
    }

    private static int FindUnquotedExeEnd(string value)
    {
        var searchFrom = 0;
        while (searchFrom < value.Length)
        {
            var idx = value.IndexOf(".exe", searchFrom, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
                return -1;

            var after = idx + 4;
            if (after == value.Length || char.IsWhiteSpace(value[after]))
                return after;

            searchFrom = after;
        }

        return -1;
    }

    private static int FindFirstWhitespace(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsWhiteSpace(value[i]))
                return i;
        }

        return -1;
    }

    private static List<string> SplitArguments(string rest)
    {
        var result = new List<string>();
        var i = 0;
        var length = rest.Length;

        while (i < length)
        {
            while (i < length && char.IsWhiteSpace(rest[i]))
                i++;

            if (i >= length)
                break;

            var current = new StringBuilder();
            var inQuotes = false;

            while (i < length)
            {
                var ch = rest[i];
                if (ch == '\\')
                {
                    var backslashCount = 0;
                    while (i < length && rest[i] == '\\')
                    {
                        backslashCount++;
                        i++;
                    }

                    if (i < length && rest[i] == '"')
                    {
                        current.Append('\\', backslashCount / 2);
                        if (backslashCount % 2 == 1)
                        {
                            current.Append('"');
                            i++;
                        }
                        else
                        {
                            inQuotes = !inQuotes;
                            i++;
                        }
                    }
                    else
                    {
                        current.Append('\\', backslashCount);
                    }

                    continue;
                }

                if (ch == '"')
                {
                    inQuotes = !inQuotes;
                    i++;
                    continue;
                }

                if (char.IsWhiteSpace(ch) && !inQuotes)
                    break;

                current.Append(ch);
                i++;
            }

            result.Add(current.ToString());
        }

        return result;
    }

    [GeneratedRegex(@"^(?:steam://uninstall/|-?uninstall\s+)([0-9]+)$", RegexOptions.IgnoreCase)]
    private static partial Regex SteamUninstallArgsRegex();

    [GeneratedRegex(@"\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}")]
    private static partial Regex GuidRegex();

    [GeneratedRegex(@"^[-/](?:quiet|passive|q[bnrf][!+\-]*)$", RegexOptions.IgnoreCase)]
    private static partial Regex ConflictingMsiUiFlagRegex();

    [GeneratedRegex(@"^unins\d{3}\.exe$", RegexOptions.IgnoreCase)]
    private static partial Regex InnoUninstallerRegex();
}
