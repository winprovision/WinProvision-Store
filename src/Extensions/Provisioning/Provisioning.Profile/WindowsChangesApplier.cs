using System.Globalization;
using System.Security;
using System.Security.Principal;
using Microsoft.Win32;
using WinProvision.Contracts.Operations;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Core.Storage;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>
/// Aplica um <see cref="WindowsChange"/> na máquina (com elevação) e no usuário atual (sem elevação).
/// O que já está como pedido não é regravado.
/// </summary>
public sealed class WindowsChangesApplier(
    IRegistryService registry,
    IProcessRunner processes,
    IElevationService elevation,
    Func<string>? userSid = null,
    Func<string, bool>? exists = null)
{
    public const string EditionKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";

    private const string CurrentUserRoot = "$userRoot='Registry::HKCU'";

    private readonly Func<string> _userSid = userSid ?? CurrentSid;
    private readonly Func<string, bool> _exists = exists ?? (path => Path.Exists(path));

    internal const string OnlyWindows11 = "não aplicado: só existe no Windows 11.";

    internal bool IsBeforeWindows11 =>
        int.TryParse(registry.GetString(RegistryHive.LocalMachine, EditionKey, "CurrentBuildNumber"), CultureInfo.InvariantCulture, out var build)
        && build < 22000;

    public async Task<OperationResult> ApplyAsync(WindowsChange change, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (change.Unsupported is { } reason)
            return Warning($"não aplicado: {reason}");
        if (change.NotOnHome && registry.GetString(RegistryHive.LocalMachine, EditionKey, "EditionID")
                ?.StartsWith("Core", StringComparison.OrdinalIgnoreCase) == true)
            return Warning("não aplicado: o Windows Home não tem este recurso.");
        var beforeWin11 = IsBeforeWindows11;
        if (change.Windows11Only && beforeWin11)
            return Warning(OnlyWindows11);

        var results = new List<OperationResult>();

        var machine = change.Actions.Where(a => a.Scopes.HasFlag(WindowsScopes.Machine)).SelectMany(action => action switch
        {
            RegistryValueAction value when !(beforeWin11 && value.Windows11Only) && !IsSet(RegistryHive.LocalMachine, value) => [Write($@"HKEY_LOCAL_MACHINE\{value.Key}", value)],
            ScriptAction script when Applies(script) => [script.Script],
            _ => Array.Empty<string>(),
        }).ToList();
        if (machine.Count > 0)
            results.Add(await PowerShellScripts.RunAsync(processes, elevation, machine, cancellationToken).ConfigureAwait(false));

        var scripts = new List<string>();
        var protectedValues = new List<string>();
        foreach (var action in change.Actions.Where(a => a.Scopes.HasFlag(WindowsScopes.CurrentUser)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (action)
            {
                case RegistryValueAction value when beforeWin11 && value.Windows11Only:
                    break;
                case RegistryValueAction value when !IsSet(RegistryHive.CurrentUser, value):
                    var written = WriteUser(value);
                    // As chaves de política do usuário só aceitam escrita de administrador.
                    if (written.ErrorCode == OperationErrorCode.ElevationRequired)
                        protectedValues.Add(Write($@"HKEY_USERS\{_userSid()}\{value.Key}", value));
                    else
                        results.Add(written);
                    break;
                case RegistryDeleteAction delete when Read(RegistryHive.CurrentUser, delete.Key, delete.Name) is not null:
                    results.Add(RegistryWrites.Guard(delete.Name, () =>
                    {
                        registry.DeleteValue(RegistryHive.CurrentUser, delete.Key, delete.Name);
                        return OperationResult.Ok();
                    }));
                    break;
                case ScriptAction script when Applies(script):
                    scripts.Add(script.Script);
                    break;
            }
        }

        if (protectedValues.Count > 0)
            results.Add(await PowerShellScripts.RunAsync(processes, elevation, protectedValues, cancellationToken).ConfigureAwait(false));
        if (scripts.Count > 0)
            results.Add(await PowerShellScripts.RunAsync(processes, null, [CurrentUserRoot, .. scripts], cancellationToken).ConfigureAwait(false));

        var failures = results.Where(r => !r.IsSuccess).ToList();
        if (failures.Count > 0)
            return OperationResult.Fail(failures[0].ErrorCode, string.Join(" ", failures.Select(f => f.Message)), failures[0].NativeExitCode);
        if (results.Any(r => r.Status == OperationStatus.PartialSuccess))
            return Warning(change.Warning ?? "aplicado em parte.");

        return results.Any(r => r.Status == OperationStatus.NeedsReboot) || (change.NeedsReboot && results.Count > 0)
            ? OperationResult.RebootRequired()
            : OperationResult.Ok();
    }

    private bool Applies(ScriptAction script) => script.OnlyIfExists is not { } path || _exists(path);

    private bool IsSet(RegistryHive hive, RegistryValueAction value) =>
        Read(hive, value.Key, value.Name) == Convert.ToString(value.Value, CultureInfo.InvariantCulture);

    // Algumas chaves recusam até a leitura sem administrador: contam como não definidas.
    private string? Read(RegistryHive hive, string key, string name)
    {
        try
        {
            return registry.GetString(hive, key, name);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            return null;
        }
    }

    private OperationResult WriteUser(RegistryValueAction value) => RegistryWrites.Guard($@"HKCU\{value.Key}", () =>
    {
        if (value.Value is int number)
            registry.SetDWord(RegistryHive.CurrentUser, value.Key, value.Name, number);
        else
            registry.SetString(RegistryHive.CurrentUser, value.Key, value.Name, (string)value.Value);
        return OperationResult.Ok();
    });

    private static string Write(string key, RegistryValueAction value)
    {
        var (data, kind) = value.Value is int number
            ? (number.ToString(CultureInfo.InvariantCulture), "DWord")
            : (PowerShellText.Quote((string)value.Value), value.Expand ? "ExpandString" : "String");
        var write = $"[Microsoft.Win32.Registry]::SetValue({PowerShellText.Quote(key)}, {PowerShellText.Quote(value.Name)}, {data}, '{kind}')";
        return value.Optional ? $"try {{ {write} }} catch {{ $wpCode = {PowerShellScripts.WarningCode} }}" : write;
    }

    private static string CurrentSid()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User!.Value;
    }

    private static OperationResult Warning(string message) => new(OperationStatus.PartialSuccess, Message: message);
}
