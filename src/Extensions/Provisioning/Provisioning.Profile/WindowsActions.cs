// Comandos adaptados de unattend-generator (modifier/*.cs) para um Windows já instalado.
// Copyright (c) 2024-2026 Christoph Schneegans. MIT License.
using WinProvision.Contracts.Provisioning;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>
/// Onde a ação vale. Para contas novas, <c>DefaultUser</c> é gravada no perfil Default e <c>NewUserLogon</c> roda no
/// primeiro logon de cada uma (o que o Windows sobrescreve ou só cria ao montar a conta).
/// </summary>
[Flags]
public enum WindowsScopes { Machine = 1, CurrentUser = 2, DefaultUser = 4, NewUserLogon = 8 }

public abstract record WindowsAction(WindowsScopes Scopes);

/// <summary>Valor do registro (<c>int</c> ou <c>string</c>). A chave é relativa a <c>HKLM</c> ou à raiz do usuário.</summary>
public sealed record RegistryValueAction(WindowsScopes Scopes, string Key, string Name, object Value, bool Expand = false)
    : WindowsAction(Scopes)
{
    /// <summary>Chave que o Windows pode proteger: não gravar na máquina é aviso, não falha do item.</summary>
    public bool Optional { get; init; }
}

public sealed record RegistryDeleteAction(WindowsScopes Scopes, string Key, string Name) : WindowsAction(Scopes);

/// <summary>
/// Trecho de PowerShell. Os de usuário usam <c>$userRoot</c> como raiz do registro. Com <see cref="OnlyIfExists"/>,
/// nada roda (nem se pede administrador) quando o arquivo ou a pasta não existe.
/// </summary>
public sealed record ScriptAction(WindowsScopes Scopes, string Script, string? OnlyIfExists = null) : WindowsAction(Scopes);

/// <summary>Um item do relatório: um ajuste, a remoção de um aplicativo ou uma opção da tela de bloqueio.</summary>
public sealed record WindowsChange(IReadOnlyList<WindowsAction> Actions)
{
    public bool NeedsReboot { get; init; }

    /// <summary>Motivo de o item não poder ser aplicado num Windows já instalado.</summary>
    public string? Unsupported { get; init; }

    /// <summary>Motivo relatado quando um script termina com <c>$wpCode = 3</c>.</summary>
    public string? Warning { get; init; }

    /// <summary>A edição Home não tem o recurso: nada é alterado.</summary>
    public bool NotOnHome { get; init; }

    /// <summary>O Windows 10 ignora o ajuste: nada é alterado.</summary>
    public bool Windows11Only { get; init; }
}

/// <summary>O que cada id de <see cref="WindowsCatalogs"/> faz no Windows instalado.</summary>
public static class WindowsChanges
{
    private const WindowsScopes Machine = WindowsScopes.Machine;
    private const WindowsScopes CurrentUser = WindowsScopes.CurrentUser;
    private const WindowsScopes User = WindowsScopes.CurrentUser | WindowsScopes.DefaultUser;
    private const string Policies = @"SOFTWARE\Policies\Microsoft";
    private const string CurrentVersion = @"SOFTWARE\Microsoft\Windows\CurrentVersion";
    private const string UserVersion = @"Software\Microsoft\Windows\CurrentVersion";
    private const string ContentDelivery = UserVersion + @"\ContentDeliveryManager";

    private static readonly string[] SuggestionValues =
    [
        "ContentDeliveryAllowed", "FeatureManagementEnabled", "OEMPreInstalledAppsEnabled", "PreInstalledAppsEnabled",
        "PreInstalledAppsEverEnabled", "SilentInstalledAppsEnabled", "SoftLandingEnabled", "SubscribedContentEnabled",
        "SubscribedContent-310093Enabled", "SubscribedContent-338387Enabled", "SubscribedContent-338388Enabled",
        "SubscribedContent-338389Enabled", "SubscribedContent-338393Enabled", "SubscribedContent-353694Enabled",
        "SubscribedContent-353696Enabled", "SubscribedContent-353698Enabled", "SystemPaneSuggestionsEnabled",
    ];

    public static WindowsChange LockScreenTips { get; } = new(
    [
        Dword(User, ContentDelivery, "RotatingLockScreenOverlayEnabled", 0),
        Dword(User, ContentDelivery, "SubscribedContent-338387Enabled", 0),
    ]);

    /// <summary>Ajustes aceitos em <c>system.tweaks</c>.</summary>
    public static WindowsChange Tweak(string id) => id switch
    {
        "DisableAppSuggestions" => new(
        [
            .. SuggestionValues.Select(name => Dword(User, ContentDelivery, name, 0)),
            Dword(Machine, Policies + @"\Windows\CloudContent", "DisableWindowsConsumerFeatures", 1),
        ]),
        // Só impede a criptografia automática: um disco já criptografado continua assim.
        "PreventDeviceEncryption" => new(
        [
            Dword(Machine, @"SYSTEM\CurrentControlSet\Control\BitLocker", "PreventDeviceEncryption", 1),
            // ConversionStatus 0 = totalmente descriptografado (Win32_EncryptableVolume.GetConversionStatus).
            Script(Machine, """
                try {
                    $volume = Get-CimInstance -Namespace 'root\cimv2\Security\MicrosoftVolumeEncryption' -ClassName Win32_EncryptableVolume -Filter "DriveLetter='$env:SystemDrive'"
                    $status = Invoke-CimMethod -InputObject $volume -MethodName GetConversionStatus
                    if ($status.ReturnValue -ne 0 -or $status.ConversionStatus -ne 0) { $wpCode = 3 }
                } catch { $wpCode = 3 }
                """),
        ])
        { Warning = "o disco do sistema já está criptografado ou não foi possível conferir; o ajuste não o descriptografa." },
        "HideEdgeFirstRun" => new([Dword(Machine, Policies + @"\Edge", "HideFirstRunExperience", 1)]),
        "MakeEdgeUninstallable" => new([])
        {
            Unsupported = "só é possível durante a instalação: a política regional fica num arquivo do sistema que pertence ao TrustedInstaller.",
        },
        "PreventAutomaticReboot" => new(
        [
            Dword(Machine, Policies + @"\Windows\WindowsUpdate\AU", "AUOptions", 4),
            Dword(Machine, Policies + @"\Windows\WindowsUpdate\AU", "NoAutoRebootWithLoggedOnUsers", 1),
            ScheduledTask("MoveActiveHours", start: false),
        ]),
        "DisableFastStartup" => new([Dword(Machine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled", 0)]),
        "EnableRemoteDesktop" => new(
        [
            Script(Machine, "& \"$env:SystemRoot\\System32\\netsh.exe\" advfirewall firewall set rule 'group=@FirewallAPI.dll,-28752' new enable=Yes | Out-Null; Assert-Exit"),
            Dword(Machine, @"SYSTEM\CurrentControlSet\Control\Terminal Server", "fDenyTSConnections", 0),
        ])
        { NotOnHome = true },
        "HardenSystemDriveAcl" => new(
            [Script(Machine, "& \"$env:SystemRoot\\System32\\icacls.exe\" \"$env:SystemDrive\\\" /remove:g '*S-1-5-11' | Out-Null; Assert-Exit")]),
        // Num Windows em uso, o Remove-Item -Recurse pode seguir a junção e apagar o conteúdo do destino.
        "DeleteJunctions" => new([])
        {
            Unsupported = "só é seguro durante a instalação: num Windows em uso, apagar junções pode quebrar programas e apagar arquivos.",
        },
        "DisableUac" => new([Dword(Machine, CurrentVersion + @"\Policies\System", "EnableLUA", 0)]) { NeedsReboot = true },
        "DisableSmartScreen" => new(
        [
            Text(Machine, CurrentVersion + @"\Explorer", "SmartScreenEnabled", "Off"),
            Dword(Machine, CurrentVersion + @"\WTDS\Components", "ServiceEnabled", 0),
            Dword(User, UserVersion + @"\AppHost", "EnableWebContentEvaluation", 0),
        ]),
        "DisableSmartAppControl" => new(
            [Dword(Machine, @"SYSTEM\CurrentControlSet\Control\CI\Policy", "VerifiedAndReputablePolicyState", 0)])
        { NeedsReboot = true },
        "DisableSystemRestore" => new([Script(Machine, "Disable-ComputerRestore -Drive \"$env:SystemDrive\\\"")]),
        "TurnOffSystemSounds" => new(
        [
            Script(User, """
                $excluded = Get-ChildItem -LiteralPath "$userRoot\AppEvents\EventLabels" |
                    Where-Object { ($_ | Get-ItemProperty).ExcludeFromCPL -eq 1 } |
                    Select-Object -ExpandProperty PSChildName
                Get-ChildItem -Path "$userRoot\AppEvents\Schemes\Apps\*\*" |
                    Where-Object -Property PSChildName -NotIn $excluded |
                    Get-ChildItem | Where-Object -Property PSChildName -EQ '.Current' | Set-ItemProperty -Name '(Default)' -Value ''
                """),
            Text(User | WindowsScopes.NewUserLogon, @"AppEvents\Schemes", "", ".None"),
            Dword(Machine, CurrentVersion + @"\Authentication\LogonUI\BootAnimation", "DisableStartupSound", 1),
        ]),
        "DisableLastAccess" => new([Script(Machine, "& \"$env:SystemRoot\\System32\\fsutil.exe\" behavior set disableLastAccess 1 | Out-Null; Assert-Exit")]),
        "DisableEdgeStartupBoost" => new(
        [
            Dword(Machine, Policies + @"\Edge\Recommended", "BackgroundModeEnabled", 0),
            Dword(Machine, Policies + @"\Edge\Recommended", "StartupBoostEnabled", 0),
        ]),
        "DeleteEdgeDesktopIcon" => new(
        [
            Script(Machine, "Remove-Item -LiteralPath \"$env:PUBLIC\\Desktop\\Microsoft Edge.lnk\"",
                Environment.ExpandEnvironmentVariables(@"%PUBLIC%\Desktop\Microsoft Edge.lnk")),
            // A Área de Trabalho do usuário pode estar redirecionada (OneDrive).
            Script(CurrentUser | WindowsScopes.NewUserLogon, """
                $link = Join-Path ([Environment]::GetFolderPath('Desktop')) 'Microsoft Edge.lnk'
                if (Test-Path -LiteralPath $link) { Remove-Item -LiteralPath $link }
                """),
        ]),
        // A tarefa dispara na inicialização; aqui ela também roda na hora.
        "PauseWindowsUpdate" => new([ScheduledTask("PauseWindowsUpdate", start: true)]),
        "DisablePointerPrecision" => new(
        [
            Text(User, @"Control Panel\Mouse", "MouseSpeed", "0"),
            Text(User, @"Control Panel\Mouse", "MouseThreshold1", "0"),
            Text(User, @"Control Panel\Mouse", "MouseThreshold2", "0"),
        ]),
        // Como no instalador, só a pasta vazia é apagada.
        "DeleteWindowsOld" => new(
        [
            Script(Machine, """
                $old = "$env:SystemDrive\Windows.old"
                if (Get-ChildItem -LiteralPath $old -Force) { $wpCode = 3 } else { Remove-Item -LiteralPath $old -Force }
                """, Environment.ExpandEnvironmentVariables(@"%SystemDrive%\Windows.old")),
        ])
        { Warning = "a pasta Windows.old guarda a instalação anterior; apague-a pela Limpeza de Disco." },
        "DisableRestartSignOn" => new([Dword(Machine, CurrentVersion + @"\Policies\System", "DisableAutomaticRestartSignOn", 1)]),
        "DisableWpbt" => new(
            [Dword(Machine, @"SYSTEM\CurrentControlSet\Control\Session Manager", "DisableWpbtExecution", 1)])
        { NeedsReboot = true },
        "PreventDeviceApps" => new(
        [
            Dword(Machine, CurrentVersion + @"\Device Metadata", "PreventDeviceMetadataFromNetwork", 1),
            Dword(Machine, CurrentVersion + @"\Device Installer", "DisableCoInstallers", 1),
        ]),
        "HideInfoTips" => new([Dword(User, UserVersion + @"\Explorer\Advanced", "ShowInfoTip", 0)]),
        _ => new([]) { Unsupported = "o app não sabe aplicar este ajuste." },
    };

    public static WindowsChange Removal(WindowsApp app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return new(
        [
            .. app.Steps.SelectMany(step => step.Kind == WindowsAppRemovalKind.Custom
                ? CustomRemoval(app.Id)
                : [Script(Machine, Removal(step))]),
        ])
        {
            Warning = app.Id == "Teams"
                ? "o Windows não deixou bloquear a instalação automática do Teams Chat (chave protegida)."
                : null,
        };
    }

    // No instalador basta o pacote provisionado; aqui também saem os já instalados para os usuários.
    private static string Removal(WindowsAppRemovalStep step)
    {
        var name = PowerShellText.Quote(step.Selector);
        return step.Kind switch
        {
            WindowsAppRemovalKind.Package => $$"""
                Get-AppxProvisionedPackage -Online | Where-Object { $_.DisplayName -eq {{name}} } |
                    Remove-AppxProvisionedPackage -AllUsers -Online | Out-Null
                Get-AppxPackage -AllUsers -Name {{name}} | ForEach-Object { Remove-AppxPackage -Package $_.PackageFullName -AllUsers }
                """,
            WindowsAppRemovalKind.Capability => $$"""
                Get-WindowsCapability -Online | Where-Object { ($_.Name -split '~')[0] -eq {{name}} -and $_.State -notin 'NotPresent', 'Removed' } |
                    Remove-WindowsCapability -Online | ForEach-Object { if ($_.RestartNeeded) { $wpCode = 3010 } }
                """,
            _ => $$"""
                Get-WindowsOptionalFeature -Online | Where-Object { $_.FeatureName -eq {{name}} -and $_.State -notin 'Disabled', 'DisabledWithPayloadRemoved' } |
                    Disable-WindowsOptionalFeature -Online -Remove -NoRestart | ForEach-Object { if ($_.RestartNeeded) { $wpCode = 3010 } }
                """,
        };
    }

    private static IEnumerable<WindowsAction> CustomRemoval(string id)
    {
        const string oobeUpdates = @"HKLM:\Software\Microsoft\WindowsUpdate\Orchestrator\UScheduler_Oobe";
        return id switch
        {
            // O OneDriveSetup.exe é protegido pelo Windows: em vez de apagá-lo, desinstala-se o OneDrive.
            "OneDrive" =>
            [
                Script(Machine, UninstallOneDrive("'/uninstall', '/allusers'"),
                    Environment.ExpandEnvironmentVariables(@"%ProgramFiles%\Microsoft OneDrive\OneDrive.exe")),
                Script(Machine, UninstallOneDrive("'/uninstall', '/allusers'"),
                    Environment.ExpandEnvironmentVariables(@"%ProgramFiles(x86)%\Microsoft OneDrive\OneDrive.exe")),
                Script(CurrentUser, UninstallOneDrive("'/uninstall'"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\OneDrive\OneDrive.exe")),
                new RegistryDeleteAction(User, UserVersion + @"\Run", "OneDriveSetup"),
            ],
            "Teams" => [Dword(Machine, CurrentVersion + @"\Communications", "ConfigureChatAutoInstall", 0) with { Optional = true }],
            "Notepad" =>
            [
                new RegistryValueAction(Machine, @"SOFTWARE\Classes\.txt\ShellNew", "ItemName", @"@C:\Windows\system32\notepad.exe,-470", Expand: true),
                Text(Machine, @"SOFTWARE\Classes\.txt\ShellNew", "NullFile", ""),
                new RegistryValueAction(Machine, @"SOFTWARE\Classes\txtfilelegacy", "FriendlyTypeName", @"@C:\Windows\system32\notepad.exe,-469", Expand: true),
                Text(Machine, @"SOFTWARE\Classes\txtfilelegacy", "", "Text Document"),
                Dword(User, @"Software\Microsoft\Notepad", "ShowStoreBanner", 0),
            ],
            "Outlook" => [Script(Machine, $"if (Test-Path '{oobeUpdates}\\OutlookUpdate') {{ Remove-Item -LiteralPath '{oobeUpdates}\\OutlookUpdate' -Recurse -Force }}")],
            "DevHome" => [Script(Machine, $"if (Test-Path '{oobeUpdates}\\DevHomeUpdate') {{ Remove-Item -LiteralPath '{oobeUpdates}\\DevHomeUpdate' -Recurse -Force }}")],
            "Copilot" =>
            [
                Script(CurrentUser | WindowsScopes.NewUserLogon, "Get-AppxPackage -Name 'Microsoft.Windows.Ai.Copilot.Provider' | Remove-AppxPackage"),
                Dword(User, @"Software\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", 1),
            ],
            "XboxApps" => [Dword(User, UserVersion + @"\GameDVR", "AppCaptureEnabled", 0)],
            "InternetExplorer" =>
            [
                Script(WindowsScopes.DefaultUser, """
                    $key = "$userRoot\Software\Microsoft\Internet Explorer\LowRegistry\Audio\PolicyConfig\PropertyStore"
                    if (-not (Test-Path -LiteralPath $key)) { New-Item -Path $key -Force | Out-Null }
                    """),
            ],
            _ => [],
        };
    }

    private static string UninstallOneDrive(string arguments) => $$"""
        $setup = "$env:SystemRoot\System32\OneDriveSetup.exe"
        if (-not (Test-Path -LiteralPath $setup)) { $setup = "$env:SystemRoot\SysWOW64\OneDriveSetup.exe" }
        $run = Start-Process -FilePath $setup -ArgumentList {{arguments}} -Wait -PassThru
        if ($run.ExitCode -ne 0) { throw "OneDriveSetup terminou com o código $($run.ExitCode)." }
        """;

    private static ScriptAction ScheduledTask(string name, bool start)
    {
        using var stream = typeof(WindowsChanges).Assembly.GetManifestResourceStream(name + ".xml")!;
        using var reader = new StreamReader(stream);
        var xml = PowerShellText.Decode(reader.ReadToEnd());
        return Script(Machine, $"Register-ScheduledTask -TaskName '{name}' -Xml {xml} -Force | Out-Null"
            + (start ? $"; Start-ScheduledTask -TaskName '{name}'" : string.Empty));
    }

    private static RegistryValueAction Dword(WindowsScopes scopes, string key, string name, int value) => new(scopes, key, name, value);

    private static RegistryValueAction Text(WindowsScopes scopes, string key, string name, string value) => new(scopes, key, name, value);

    private static ScriptAction Script(WindowsScopes scopes, string script, string? onlyIfExists = null) => new(scopes, script, onlyIfExists);
}
