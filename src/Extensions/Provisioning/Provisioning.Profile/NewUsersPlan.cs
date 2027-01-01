using System.Globalization;
using Microsoft.Win32;
using WinProvision.Contracts.Provisioning;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>Um ajuste por usuário do perfil, para as contas criadas depois.</summary>
public sealed record NewUserItem(string Name, string Description)
{
    /// <summary>PowerShell que grava no perfil Default carregado (<c>$userRoot</c> é a raiz dele).</summary>
    public IReadOnlyList<string> Hive { get; init; } = [];

    /// <summary>PowerShell que roda no primeiro logon de cada conta nova, como o próprio usuário.</summary>
    public IReadOnlyList<string> Logon { get; init; } = [];

    /// <summary>Imagem copiada para a pasta da máquina antes do primeiro logon.</summary>
    public WallpaperItem? Image { get; init; }

    public WallpaperFit Fit { get; init; }

    /// <summary>Só vale se o papel de parede chegar à pasta da máquina (bloquear antes prenderia o padrão).</summary>
    public bool RequiresWallpaper { get; init; }

    /// <summary>O Explorador só mostra o ajuste depois de reiniciar.</summary>
    public bool Visual { get; init; }

    public bool Windows11Only { get; init; }

    /// <summary>O que o item não consegue fazer para contas novas, e por quê.</summary>
    public string? Warning { get; init; }

    public bool HasWork => Hive.Count > 0 || Logon.Count > 0 || Image is not null;
}

/// <summary>
/// Separa o que o perfil grava por usuário. O que o Windows sobrescreve ao criar a conta (tema, papel de parede, barra
/// de tarefas, Explorador, sons) vai para o primeiro logon; o resto é gravado direto no perfil Default.
/// </summary>
public static class NewUsersPlan
{
    public const string Mount = "WinProvisionDefault";

    private const string MountPointsKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\MountPoints2\";
    private const string ExecutionPolicyKey = @"Software\Microsoft\PowerShell\1\ShellIds\Microsoft.PowerShell";

    public static IReadOnlyList<NewUserItem> Build(ProvisioningProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var items = new List<NewUserItem>();
        var appearance = profile.Appearance;
        var system = profile.System;

        if (appearance?.Theme is { } theme)
            items.Add(new("theme", "aplicar o tema") { Logon = [.. ThemeApplier.Values(theme).Select(Logon)], Visual = true });
        if (appearance?.Taskbar is { } taskbar && TaskbarApplier.HasSettings(taskbar))
            items.Add(Taskbar(taskbar));

        var wallpaper = appearance?.Wallpaper;
        var slideshow = wallpaper?.Mode == WallpaperMode.Slideshow;
        if (slideshow)
            items.Add(new("wallpaper", "definir o papel de parede")
            {
                Warning = "a apresentação de slides não vai para novos usuários: o Windows só a configura na sessão da própria conta.",
            });
        else if (wallpaper is { Mode: WallpaperMode.Single, Items.Count: > 0 })
            items.Add(new("wallpaper", "definir o papel de parede") { Image = wallpaper.Items[0], Fit = wallpaper.Fit });

        if (wallpaper is not null)
            items.Add(WallpaperLock(wallpaper.LockChanges, slideshow));

        if (system?.Explorer is { } explorer && SystemSettingsApplier.ExplorerValues(explorer).Count > 0)
            items.Add(new("explorer", "ajustar o Explorador")
            {
                Visual = true,
                Logon = [.. SystemSettingsApplier.ExplorerValues(explorer)
                    .Select(v => Logon((SystemSettingsApplier.AdvancedKey, v.Name, v.Value)))],
            });

        if (system?.PowerShellExecutionPolicy is not null)
            items.Add(new("powershellPolicy", "permitir scripts do PowerShell (RemoteSigned)")
            {
                Hive = [Set(HiveRoot(ExecutionPolicyKey), "ExecutionPolicy", PowerShellText.Quote("RemoteSigned"), "String")],
            });

        if (system?.Terminal is not null)
            items.Add(new("terminal", "ajustar o Windows Terminal")
            {
                Warning = "o settings.json do Terminal só existe depois que a conta o abre; aplique o perfil nela.",
            });

        // Os valores não entram na descrição: ela vai para o log.
        foreach (var variable in system?.EnvironmentVariables?.Where(v => v.Scope == EnvironmentScope.User) ?? [])
            items.Add(new($"env:{variable.Scope}:{variable.Name}", $"gravar a variável {variable.Name}")
            {
                Hive = [Set(HiveRoot("Environment"), variable.Name!, PowerShellText.Decode(variable.Value!),
                    variable.Value!.Contains('%', StringComparison.Ordinal) ? "ExpandString" : "String")],
            });

        if (appearance?.LockScreen?.DisableTips == true)
            AddChange(items, "lockScreenTips", "desligar as dicas e os anúncios da tela de bloqueio", WindowsChanges.LockScreenTips);
        foreach (var setting in ProfileChanges.Build(profile))
            AddChange(items, setting.Name, setting.Description, setting.Change, setting.Visual);
        foreach (var id in system?.Tweaks ?? [])
            AddChange(items, $"tweak:{id}", $"aplicar o ajuste {WindowsCatalogs.Tweaks.First(t => t.Id == id).Name}",
                WindowsChanges.Tweak(id));
        foreach (var id in system?.RemovedApps ?? [])
        {
            var app = WindowsCatalogs.Apps.First(a => a.Id == id);
            AddChange(items, $"app:{id}", $"ajustar a remoção de {app.Name}", WindowsChanges.Removal(app));
        }

        // Por último: um mapeamento demorado não atrasa os outros ajustes do primeiro logon.
        foreach (var drive in system?.NetworkDrives ?? [])
            items.Add(Drive(drive));

        return items;
    }

    private static NewUserItem Taskbar(TaskbarSection taskbar)
    {
        var logon = TaskbarApplier.Values(taskbar).Select(Logon).ToList();
        var warnings = new List<string>();
        if (taskbar.ShowWidgets is { } widgets)
        {
            logon.Add(Logon((TaskbarApplier.AdvancedKey, "TaskbarDa", widgets ? 1 : 0)));
            warnings.Add("o Windows pode recusar o ajuste de Widgets na conta nova (chave protegida).");
        }

        if (taskbar.AutoHide is not null)
            warnings.Add("ocultar a barra automaticamente não vai para novos usuários: só existe na sessão da própria conta.");

        return new("taskbar", "ajustar a barra de tarefas")
        {
            Visual = true,
            Logon = logon,
            Warning = warnings.Count > 0 ? string.Join(" ", warnings) : null,
        };
    }

    private static NewUserItem WallpaperLock(bool locked, bool slideshow)
    {
        var description = locked ? "bloquear a troca do papel de parede" : "liberar a troca do papel de parede";
        if (locked && slideshow)
            return new("wallpaperLock", description) { Warning = "sem o papel de parede, o bloqueio não vai para novos usuários." };

        return new("wallpaperLock", description)
        {
            RequiresWallpaper = locked,
            Hive = [locked
                ? Set(HiveRoot(WallpaperLockPolicy.SubKey), WallpaperLockPolicy.ValueName, "1", "DWord")
                : Delete(WallpaperLockPolicy.SubKey, WallpaperLockPolicy.ValueName)],
        };
    }

    private static NewUserItem Drive(NetworkDriveItem drive)
    {
        var letter = drive.Letter!.ToUpperInvariant();
        var path = drive.Path!.TrimEnd('\\');
        var logon = new List<string>
        {
            // Sem entrada: o net use não fica esperando usuário e senha numa janela oculta.
            $"$null | & \"$env:SystemRoot\\System32\\net.exe\" use {PowerShellText.Quote(letter)} {PowerShellText.Quote(path)} /persistent:{(drive.Persistent ? "yes" : "no")} | Out-Null\n"
            + "if ($LASTEXITCODE -ne 0) { throw \"net use terminou com o código $LASTEXITCODE.\" }",
        };
        if (!string.IsNullOrWhiteSpace(drive.Label))
            logon.Add(Set(UserRoot(MountPointsKey + path.Replace('\\', '#')), "_LabelFromReg", PowerShellText.Quote(drive.Label), "String"));

        return new($"drive:{drive.Letter}", $"mapear {drive.Letter} para {drive.Path} no primeiro logon") { Logon = logon };
    }

    private static void AddChange(List<NewUserItem> items, string name, string description, WindowsChange change, bool visual = false)
    {
        var hive = new List<string>();
        var logon = new List<string>();
        foreach (var action in change.Actions)
        {
            if (action.Scopes.HasFlag(WindowsScopes.DefaultUser))
            {
                hive.Add(action switch
                {
                    RegistryValueAction value => Set(HiveRoot(value.Key), value.Name, Data(value.Value), Kind(value.Value, value.Expand)),
                    RegistryDeleteAction delete => Delete(delete.Key, delete.Name),
                    ScriptAction script => script.Script,
                    _ => throw new InvalidOperationException(action.GetType().Name),
                });
            }

            if (action.Scopes.HasFlag(WindowsScopes.NewUserLogon))
            {
                logon.Add(action switch
                {
                    RegistryValueAction value => Set(UserRoot(value.Key), value.Name, Data(value.Value), Kind(value.Value, value.Expand)),
                    ScriptAction script => script.Script,
                    _ => throw new InvalidOperationException(action.GetType().Name),
                });
            }
        }

        if (hive.Count > 0 || logon.Count > 0)
            items.Add(new(name, description) { Hive = hive, Logon = logon, Visual = visual, Windows11Only = change.Windows11Only });
    }

    internal static string HiveRoot(string key) => $@"HKEY_USERS\{Mount}\{key}";

    internal static string UserRoot(string key) => $@"HKEY_CURRENT_USER\{key}";

    internal static string Set(string key, string name, string data, string kind) =>
        $"[Microsoft.Win32.Registry]::SetValue({PowerShellText.Quote(key)}, {PowerShellText.Quote(name)}, {data}, '{kind}')";

    private static string Logon((string Key, string Name, int Value) value) =>
        Set(UserRoot(value.Key), value.Name, Data(value.Value), "DWord");

    private static string Data(object value) =>
        value is int number ? number.ToString(CultureInfo.InvariantCulture) : PowerShellText.Quote((string)value);

    private static string Kind(object value, bool expand) => value is int ? "DWord" : expand ? "ExpandString" : "String";

    // Pela API do .NET, com a chave fechada na hora: um identificador aberto impediria o reg unload.
    internal static string Delete(string key, string name) =>
        $"$key = [Microsoft.Win32.Registry]::Users.OpenSubKey({PowerShellText.Quote($@"{Mount}\{key}")}, $true)\n"
        + $"if ($key) {{ try {{ $key.DeleteValue({PowerShellText.Quote(name)}, $false) }} finally {{ $key.Dispose() }} }}";
}
