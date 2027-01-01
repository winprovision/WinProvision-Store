// Comandos adaptados de unattend-generator (modifier/*.cs) para um Windows já instalado.
// Copyright (c) 2024-2026 Christoph Schneegans. MIT License.
using System.Globalization;
using System.Text;
using WinProvision.Contracts.Provisioning;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>Um ajuste do perfil que vira uma etapa; <see cref="Visual"/> pede a atualização do Explorador.</summary>
public sealed record ProfileChange(string Name, string Description, WindowsChange Change, bool Visual = false);

/// <summary>Aparência, teclado, pesquisa e isolamento de núcleo do perfil, como <see cref="WindowsChange"/>.</summary>
public static class ProfileChanges
{
    private const WindowsScopes Machine = WindowsScopes.Machine;
    private const WindowsScopes User = WindowsScopes.CurrentUser | WindowsScopes.DefaultUser;
    // O que o Windows sobrescreve ao montar a conta: nas novas, só no primeiro logon.
    private const WindowsScopes Session = WindowsScopes.CurrentUser | WindowsScopes.NewUserLogon;

    private const string Version = @"Software\Microsoft\Windows\CurrentVersion";
    private const string Advanced = Version + @"\Explorer\Advanced";
    private const string Dwm = @"Software\Microsoft\Windows\DWM";
    private const string DeviceGuard = @"SYSTEM\CurrentControlSet\Control\DeviceGuard";
    private const string StickyKey = @"Control Panel\Accessibility\StickyKeys";

    public static IReadOnlyList<ProfileChange> Build(ProvisioningProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var changes = new List<ProfileChange>();
        var appearance = profile.Appearance;
        var system = profile.System;

        if (appearance?.StartMenu?.RemovePins == true)
            changes.Add(new("startPins", "remover os aplicativos fixados no Iniciar", StartPins()));
        if (appearance?.StartMenu?.Folders is { } folders)
            changes.Add(new("startFolders", "escolher as pastas do Iniciar", StartFolders(folders), Visual: true));
        if (appearance?.DesktopIcons is { } icons)
            changes.Add(new("desktopIcons", "escolher os ícones da Área de Trabalho", DesktopIcons(icons), Visual: true));
        if (appearance?.VisualEffects is { } effects)
            changes.Add(new("visualEffects", "ajustar os efeitos visuais", VisualEffects(effects), Visual: true));
        if (system?.DisableBingResults == true)
            changes.Add(new("bingResults", "tirar os resultados do Bing da pesquisa",
                new([Dword(User, @"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1)]), Visual: true));
        if (system?.Keyboard is { } keyboard)
        {
            if (keyboard.NumLock is not null || keyboard.CapsLock is not null || keyboard.ScrollLock is not null)
                changes.Add(new("lockKeys", "ajustar Num Lock, Caps Lock e Scroll Lock", LockKeys(keyboard)));
            if (keyboard.StickyKeys is { } sticky)
                changes.Add(new("stickyKeys", "ajustar as teclas de aderência", StickyKeys(sticky)));
        }

        if (system?.DisableCoreIsolation == true)
            changes.Add(new("coreIsolation", "desligar o isolamento de núcleo", new(
            [
                Dword(Machine, DeviceGuard, "EnableVirtualizationBasedSecurity", 0),
                Dword(Machine, DeviceGuard + @"\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled", 0),
            ])
            { NeedsReboot = true }));
        return changes;
    }

    // Política do Windows (a mesma que o instalador grava): vale para todas as contas.
    private static WindowsChange StartPins() => new(
    [
        new RegistryValueAction(Machine, @"SOFTWARE\Microsoft\PolicyManager\current\device\Start", "ConfigureStartPins", """{"pinnedList":[]}"""),
    ])
    { Windows11Only = true };

    private static WindowsChange StartFolders(List<string> selected)
    {
        var bytes = WindowsCatalogs.StartFolders
            .Where(folder => selected.Contains(folder.Id))
            .SelectMany(folder => Convert.FromBase64String(folder.Bytes))
            .ToArray();
        return new(
        [
            new ScriptAction(Session, $$"""
                $key = 'Registry::HKCU\{{Version}}\Start'
                if (-not (Test-Path -LiteralPath $key)) { New-Item -Path $key -Force | Out-Null }
                Set-ItemProperty -LiteralPath $key -Name 'VisiblePlaces' -Value ([byte[]][Convert]::FromBase64String('{{Convert.ToBase64String(bytes)}}')) -Type Binary
                """),
        ])
        { Windows11Only = true };
    }

    private static WindowsChange DesktopIcons(List<string> visible) => new(
    [
        .. new[] { "ClassicStartMenu", "NewStartPanel" }.SelectMany(panel => WindowsCatalogs.DesktopIcons.Select(icon =>
            Dword(Session, $@"{Version}\Explorer\HideDesktopIcons\{panel}", icon.Clsid, visible.Contains(icon.Id) ? 0 : 1)
                with { Windows11Only = WindowsCompatibility.IsWindows11OnlyDesktopIcon(icon.Id) })),
    ]);

    // VisualFXSetting só marca a opção escolhida; quem muda o efeito são os valores e o SystemParametersInfo de cada um.
    private static WindowsChange VisualEffects(VisualEffectsSection section)
    {
        var setting = section.Mode switch
        {
            VisualEffectsMode.BestAppearance => 1,
            VisualEffectsMode.BestPerformance => 2,
            _ => 3,
        };
        bool On(string id) => setting == 1 || (setting == 3 && section.Effects?.Contains(id) == true);
        int Flag(string id) => On(id) ? 1 : 0;

        var script = new StringBuilder("""
            Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class WpEffects {
            [StructLayout(LayoutKind.Sequential)] public struct ANIMATIONINFO { public uint cbSize; public int iMinAnimate; }
            [DllImport("user32.dll", SetLastError = true)] static extern bool SystemParametersInfo(uint action, uint param, IntPtr value, uint flags);
            [DllImport("user32.dll", SetLastError = true)] static extern bool SystemParametersInfo(uint action, uint param, ref ANIMATIONINFO value, uint flags);
            public static bool Value(uint action, bool on) { return SystemParametersInfo(action, 0, new IntPtr(on ? 1 : 0), 3); }
            public static bool Param(uint action, bool on) { return SystemParametersInfo(action, on ? 1u : 0u, IntPtr.Zero, 3); }
            public static bool Animation(bool on) { var info = new ANIMATIONINFO { cbSize = 8, iMinAnimate = on ? 1 : 0 }; return SystemParametersInfo(0x49, 8, ref info, 3); } }'
            $failed = @()

            """);
        (string Id, string Method, int Action)[] calls =
        [
            ("ControlAnimations", "Value", 0x1043), ("MenuAnimation", "Value", 0x1003), ("TooltipAnimation", "Value", 0x1017),
            ("SelectionFade", "Value", 0x1015), ("CursorShadow", "Value", 0x101B), ("ComboBoxAnimation", "Value", 0x1005),
            ("ListBoxSmoothScrolling", "Value", 0x1007), ("DropShadow", "Value", 0x1025),
            ("DragFullWindows", "Param", 0x25), ("FontSmoothing", "Param", 0x4B),
        ];
        foreach (var (id, method, action) in calls)
            script.AppendLine(CultureInfo.InvariantCulture, $"if (-not [WpEffects]::{method}({action}, ${(On(id) ? "true" : "false")})) {{ $failed += '{id}' }}");
        script.AppendLine(CultureInfo.InvariantCulture, $"if (-not [WpEffects]::Animation(${(On("AnimateMinMax") ? "true" : "false")})) {{ $failed += 'AnimateMinMax' }}");
        script.Append("if ($failed) { throw \"o Windows recusou: $($failed -join ', ').\" }");

        return new(
        [
            // O padrão das opções "Melhor aparência/desempenho" para todas as contas.
            .. WindowsCatalogs.VisualEffects.Select(effect =>
                Dword(Machine, $@"{Version}\Explorer\VisualEffects\{effect}", "DefaultValue", Flag(effect))),
            Dword(Session, Version + @"\Explorer\VisualEffects", "VisualFXSetting", setting),
            Dword(Session, Advanced, "TaskbarAnimations", Flag("TaskbarAnimations")),
            Dword(Session, Advanced, "ListviewShadow", Flag("ListviewShadow")),
            Dword(Session, Advanced, "ListviewAlphaSelect", Flag("ListviewAlphaSelect")),
            Dword(Session, Advanced, "IconsOnly", 1 - Flag("ThumbnailsOrIcon")),
            Dword(Session, Dwm, "EnableAeroPeek", Flag("DWMAeroPeekEnabled")),
            Dword(Session, Dwm, "AlwaysHibernateThumbnails", Flag("DWMSaveThumbnailEnabled")),
            new ScriptAction(Session, script.ToString()),
        ]);
    }

    private static WindowsChange LockKeys(KeyboardSection keyboard)
    {
        (LockKeyState? State, int Indicator, byte ScanCode, int VirtualKey, string Name)[] keys =
        [
            (keyboard.CapsLock, 1, 0x3A, 0x14, "CapsLock"),
            (keyboard.NumLock, 2, 0x45, 0x90, "NumLock"),
            (keyboard.ScrollLock, 4, 0x46, 0x91, "Scroll"),
        ];
        var actions = new List<WindowsAction>();
        // Desativada também zera o indicador, como no arquivo de resposta.
        var toggled = keys.Where(k => k.State is not null).ToList();
        if (toggled.Count > 0)
        {
            var mask = toggled.Sum(k => k.Indicator);
            var on = toggled.Where(k => k.State == LockKeyState.On).Sum(k => k.Indicator);
            // Só os bits das teclas escolhidas mudam.
            string Indicators(string root) => string.Create(CultureInfo.InvariantCulture, $$"""
                $key = "{{root}}\Control Panel\Keyboard"
                $current = [int64](Get-ItemProperty -LiteralPath $key).InitialKeyboardIndicators
                Set-ItemProperty -LiteralPath $key -Name 'InitialKeyboardIndicators' -Type String -Value (($current -band (-bnot [int64]{{mask}})) -bor {{on}})
                """);

            actions.Add(new ScriptAction(Machine, Indicators(@"Registry::HKEY_USERS\.DEFAULT")));
            actions.Add(new ScriptAction(WindowsScopes.DefaultUser, Indicators("$userRoot")));
            // O Windows grava o estado atual ao sair da conta: sem acionar a tecla agora, o valor seria perdido.
            actions.Add(new ScriptAction(Session, Indicators("Registry::HKEY_CURRENT_USER") + "\n" + """
                Add-Type -AssemblyName System.Windows.Forms
                Add-Type -TypeDefinition 'using System.Runtime.InteropServices; public static class WpKeys { [DllImport("user32.dll")] public static extern void keybd_event(byte key, byte scan, uint flags, System.UIntPtr extra); }'
                """ + "\n" + string.Join('\n', toggled.Select(k => string.Create(CultureInfo.InvariantCulture,
                $"if ([System.Windows.Forms.Control]::IsKeyLocked('{k.Name}') -ne ${(k.State == LockKeyState.On ? "true" : "false")}) {{ [WpKeys]::keybd_event({k.VirtualKey}, {k.ScanCode}, 1, [UIntPtr]::Zero); [WpKeys]::keybd_event({k.VirtualKey}, {k.ScanCode}, 3, [UIntPtr]::Zero) }}")))));
        }

        if (toggled.Count > 0)
            actions.Add(ScancodeMap(
                [.. keys.Where(k => k.State == LockKeyState.Disabled).Select(k => k.ScanCode)],
                [.. toggled.Select(k => k.ScanCode)]));

        return new(actions)
        {
            Warning = "já existe um remapeamento de teclas (Scancode Map) neste PC; ele foi mantido e as teclas não foram desligadas.",
        };
    }

    /// <summary>
    /// Um mapa que o WinProvision gerou (qualquer combinação das três teclas) é trocado, mantendo desativada a tecla que o
    /// perfil não cita. Outro mapa é um remapeamento do usuário: não é sobrescrito.
    /// </summary>
    private static ScriptAction ScancodeMap(IReadOnlyList<byte> disabled, IReadOnlyList<byte> chosen)
    {
        byte[] all = [0x3A, 0x45, 0x46];
        static string Map(IReadOnlyList<byte> codes) =>
            codes.Count == 0 ? "" : Convert.ToBase64String(WindowsCatalogs.DisabledKeysScancodeMap(codes));
        var replacements = string.Join("; ", Enumerable.Range(1, 7).Select(mask =>
        {
            var owned = all.Where((_, i) => (mask & (1 << i)) != 0).ToList();
            var next = all.Where(code => disabled.Contains(code) || (owned.Contains(code) && !chosen.Contains(code))).ToList();
            return $"'{Map(owned)}' = '{Map(next)}'";
        }));
        return new(Machine, $$"""
            $key = 'Registry::HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Keyboard Layout'
            $wanted = '{{Map([.. all.Where(disabled.Contains)])}}'
            $own = @{ {{replacements}} }
            $old = (Get-ItemProperty -LiteralPath $key).'Scancode Map'
            $current = if ($null -eq $old) { '' } else { [Convert]::ToBase64String($old) }
            $next = $current
            if ($current -eq '') { $next = $wanted }
            elseif ($own.ContainsKey($current)) { $next = $own[$current] }
            elseif ($wanted -ne '') { $wpCode = 3 }
            if ($next -cne $current) {
                if ($next -eq '') { Remove-ItemProperty -LiteralPath $key -Name 'Scancode Map' }
                else { Set-ItemProperty -LiteralPath $key -Name 'Scancode Map' -Type Binary -Value ([byte[]][Convert]::FromBase64String($next)) }
                $wpCode = 3010
            }
            """);
    }

    private static WindowsChange StickyKeys(StickyKeysSection sticky)
    {
        var flags = WindowsCatalogs.StickyKeysValue(sticky.Mode == StickyKeysMode.Custom ? sticky.Flags ?? [] : []);
        var text = flags.ToString(CultureInfo.InvariantCulture);
        return new(
        [
            // Tela de logon.
            new ScriptAction(Machine, $@"Set-ItemProperty -LiteralPath 'Registry::HKEY_USERS\.DEFAULT\{StickyKey}' -Name 'Flags' -Type String -Value '{text}'"),
            new RegistryValueAction(User, StickyKey, "Flags", text),
            // Vale já nesta sessão.
            new ScriptAction(Session, $$"""
                Add-Type -TypeDefinition 'using System.Runtime.InteropServices; public static class WpSticky {
                [StructLayout(LayoutKind.Sequential)] public struct STICKYKEYS { public uint cbSize; public uint dwFlags; }
                [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint action, uint param, ref STICKYKEYS value, uint flags);
                public static bool Set(uint flags) { var keys = new STICKYKEYS { cbSize = 8, dwFlags = flags }; return SystemParametersInfo(0x3B, 8, ref keys, 3); } }'
                if (-not [WpSticky]::Set({{text}})) { throw 'as teclas de aderência não foram aplicadas.' }
                """),
        ]);
    }

    private static RegistryValueAction Dword(WindowsScopes scopes, string key, string name, int value) => new(scopes, key, name, value);
}
