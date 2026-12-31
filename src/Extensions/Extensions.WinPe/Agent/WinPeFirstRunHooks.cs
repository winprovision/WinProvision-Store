using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using WinProvision.Contracts.Provisioning;
using WinProvision.Contracts.WinPe;

namespace WinProvision.Extensions.WinPe.Agent;

/// <summary>
/// Faz o Windows recém-aplicado instalar o WinProvision e aplicar <c>C:\WinProvision\App</c>, por dois gatilhos da
/// Microsoft. <c>SetupComplete.cmd</c> (SYSTEM) só instala o MSI; o Windows o ignora com chave OEM, exceto no Enterprise e
/// no Server. Por isso o <c>FirstLogonCommands</c> instala o que faltar e só agenda a aplicação: o Windows não mostra a área
/// de trabalho enquanto esses comandos rodam, e a animação do primeiro logon cobriria a tela de andamento. A tarefa
/// <see cref="ApplyTaskName"/> (mesmo usuário, elevada, interativa) espera a área de trabalho, aplica a pasta e abre o
/// aplicativo. Sem arquivo de resposta é criado um que só tem esses comandos, então o OOBE continua fazendo todas as perguntas.
/// Um terceiro gatilho, na pasta Inicializar de todos os usuários, cobre o app que não chegou a ser instalado (chave OEM com
/// primeira conta comum): só age no logon de um administrador e sai assim que o MSI é instalado.
/// </summary>
/// <remarks>
/// https://learn.microsoft.com/windows-hardware/manufacture/desktop/add-a-custom-script-to-windows-setup
/// https://learn.microsoft.com/windows-hardware/customize/desktop/unattend/microsoft-windows-shell-setup-firstlogoncommands
/// https://learn.microsoft.com/windows-hardware/manufacture/desktop/windows-setup-automation-overview
/// https://learn.microsoft.com/powershell/module/scheduledtasks/register-scheduledtask
/// </remarks>
internal static partial class WinPeFirstRunHooks
{
    internal const string ScriptName = ProvisioningMediaLayout.FirstRunScriptName;
    internal const string OriginalSetupComplete = "SetupComplete.original.cmd";
    internal const string OpenTaskName = "WinProvision Open App";
    internal const string CleanupTaskName = ProvisioningMediaLayout.AnswerCleanupTaskName;
    internal const string ApplyTaskName = ProvisioningMediaLayout.FirstRunApplyTaskName;

    /// <summary>Guarda o número de vezes que a tarefa começou; o primeiro logon o usa para saber que ela começou.</summary>
    internal const string ApplyAttemptsFileName = "WinProvisionFirstRun.apply";

    /// <summary>
    /// Com a chave presente, o Windows não pergunta se o computador pode ser descoberto na rede, que fica como pública.
    /// A Microsoft a documenta para o Windows 7 e o Server 2008 R2:
    /// https://learn.microsoft.com/previous-versions/windows/it-pro/windows-server-2008-R2-and-2008/gg252535(v=ws.10)
    /// </summary>
    internal const string NetworkPromptOffKey = @"HKLM:\SYSTEM\CurrentControlSet\Control\Network\NewNetworkWindowOff";

    /// <summary>
    /// Com o valor no perfil Default, o Windows 11 não abre o Iniciar sozinho no primeiro logon, por cima da tela de
    /// preparação. A Microsoft não o documenta; a fonte é da comunidade:
    /// https://oofhours.com/2024/04/27/new-tweak-added-to-autopilot-branding/
    /// </summary>
    internal const string StartShownKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    internal const string StartShownValue = "StartShownOnUpgrade";

    /// <summary>Existe só quando foi a mídia que criou o valor: sem ele, nada é apagado.</summary>
    internal const string StartMarkerFileName = "WinProvisionFirstRun.startmenu";
    internal const string RestoreStartTaskName = "WinProvision Restore Start Menu";

    /// <summary>Onde o perfil Default é carregado enquanto o valor é gravado ou apagado.</summary>
    internal const string DefaultHiveMount = @"HKLM\WinProvisionDefault";

    internal const string AwaitAdministratorName = "WinProvisionAwaitAdministrator.cmd";
    internal const string StartupFolder = @"ProgramData\Microsoft\Windows\Start Menu\Programs\StartUp";

    internal static readonly string[] ProtectedDataFiles =
    [
        @"ProgramData\WinProvision\provisioning.log",
        @"ProgramData\WinProvision\App\keep",
        @"ProgramData\WinProvision\LockScreen\keep",
        @"ProgramData\WinProvision\Logs\first-run.log",
        @"ProgramData\WinProvision\Logs\first-run-msi-SetupComplete.log",
        @"ProgramData\WinProvision\Logs\first-run-msi-FirstLogon.log",
        @"ProgramData\WinProvision\Logs\collection-apply.log",
        @"ProgramData\WinProvision\Logs\collection-setup.log",
    ];

    /// <summary>Chave volátil do usuário: o Windows a apaga no fim da sessão.</summary>
    internal const string LogonMarkerKey = @"Software\WinProvisionFirstRunThisLogon";

    private const string Component = "Microsoft-Windows-Shell-Setup";
    private static readonly XNamespace Ns = "urn:schemas-microsoft-com:unattend";
    private static readonly XNamespace Wcm = "http://schemas.microsoft.com/WMIConfig/2002/State";

    // O Windows aplicado sempre inicia como C:, qualquer que seja a letra dele no WinPE.
    private const string InstalledScript = @"C:\Windows\Setup\Scripts\" + ScriptName;

    // O arquivo de resposta pode declarar windows-1252 e outras páginas que o .NET só conhece com este provedor.
    static WinPeFirstRunHooks() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    internal static async Task InstallAsync(IWinPePartitionFileSystem fileSystem, string windowsRoot, CancellationToken cancellationToken)
    {
        var scripts = Path.Combine(windowsRoot, "Windows", "Setup", "Scripts");
        fileSystem.CreateDirectory(scripts);

        // Com BOM: sem ele o PowerShell 5.1 lê o arquivo na página ANSI.
        fileSystem.WriteAllText(Path.Combine(scripts, ScriptName), "\uFEFF" + BuildScript());
        await HookSetupCompleteAsync(fileSystem, scripts, cancellationToken).ConfigureAwait(false);
        HookFirstLogon(fileSystem, windowsRoot);
        HookAdministratorLogon(fileSystem, windowsRoot);
        CreateLogFiles(fileSystem, windowsRoot);
        // Criado aqui, e não pelo primeiro comando: os FirstLogonCommands podem começar juntos, e o SetupComplete não roda
        // com chave OEM. A limpeza, o último comando, o apaga.
        fileSystem.WriteAllText(Path.Combine(scripts, ProvisioningMediaLayout.FirstRunPendingName), "");
    }

    // Uma conta comum cria pastas em ProgramData e poderia trocar uma vazia por uma junção, desviando o que o processo
    // elevado grava. Criados aqui, os arquivos são dos administradores: a conta comum não os apaga nem os substitui, e uma
    // pasta que não está vazia não vira junção. As permissões herdadas ficam, para o aplicativo continuar registrando.
    private static void CreateLogFiles(IWinPePartitionFileSystem fileSystem, string windowsRoot)
    {
        foreach (var relative in ProtectedDataFiles)
        {
            var path = Path.Combine(windowsRoot, relative);
            fileSystem.CreateDirectory(Path.GetDirectoryName(path)!);
            if (!fileSystem.FileExists(path))
                fileSystem.WriteAllText(path, "");
        }
    }

    // Um arquivo, e não a chave Run: dispensa carregar o registro do Windows aplicado. Só administradores escrevem na pasta.
    private static void HookAdministratorLogon(IWinPePartitionFileSystem fileSystem, string windowsRoot)
    {
        var startup = Path.Combine(windowsRoot, StartupFolder);
        fileSystem.CreateDirectory(startup);
        fileSystem.WriteAllText(Path.Combine(startup, AwaitAdministratorName),
            "@echo off\r\n"
            + $"\"%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe\" -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File \"%SystemRoot%\\Setup\\Scripts\\{ScriptName}\" -Phase AwaitAdministrator\r\n");
    }

    private static async Task HookSetupCompleteAsync(IWinPePartitionFileSystem fileSystem, string scripts, CancellationToken cancellationToken)
    {
        var target = Path.Combine(scripts, "SetupComplete.cmd");
        var hasOriginal = fileSystem.FileExists(target);
        if (hasOriginal)
        {
            if (fileSystem.ReadAllText(target)?.Contains(ScriptName, StringComparison.OrdinalIgnoreCase) == true)
                return;

            // Cópia byte a byte: o script do $OEM$ pode estar em ANSI ou OEM.
            await fileSystem.CopyFileAsync(target, Path.Combine(scripts, OriginalSetupComplete), cancellationToken).ConfigureAwait(false);
        }

        // O nosso vem primeiro: um "exit" no script original não deixaria chegar a ele.
        fileSystem.WriteAllText(target,
            "@echo off\r\n"
            + $"\"%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe\" -NoProfile -ExecutionPolicy Bypass -File \"%~dp0{ScriptName}\" -Phase SetupComplete\r\n"
            + (hasOriginal ? $"call \"%~dp0{OriginalSetupComplete}\"\r\n" : string.Empty));
    }

    private static void HookFirstLogon(IWinPePartitionFileSystem fileSystem, string windowsRoot)
    {
        var panther = Path.Combine(windowsRoot, "Windows", "Panther");
        string[] targets = [Path.Combine(panther, "unattend.xml"), Path.Combine(panther, "Unattend", "unattend.xml")];

        // Um arquivo criado no Panther tem prioridade sobre estes; o que houver neles é a base, para não se perder.
        var source = targets.Concat(
            [
                Path.Combine(windowsRoot, "Windows", "System32", "Sysprep", "unattend.xml"),
                Path.Combine(windowsRoot, "unattend.xml"),
                Path.Combine(windowsRoot, "autounattend.xml"),
            ])
            .FirstOrDefault(fileSystem.FileExists);
        var fallback = source is null ? null : fileSystem.ReadAllBytes(source);

        fileSystem.CreateDirectory(Path.Combine(panther, "Unattend"));
        foreach (var target in targets)
        {
            var current = fileSystem.FileExists(target) ? fileSystem.ReadAllBytes(target) : fallback;
            fileSystem.WriteAllText(target, AddFirstLogonCommand(current));
        }
    }

    /// <summary>O arquivo de resposta com o comando do primeiro logon, sem o trecho antigo que aplicava a mesma pasta.</summary>
    internal static string AddFirstLogonCommand(byte[]? answerXml)
    {
        XDocument document;
        if (answerXml is not { Length: > 0 })
        {
            document = new XDocument(new XElement(Ns + "unattend"));
        }
        else
        {
            // Dos bytes, para o XmlReader seguir o BOM ou a codificação declarada.
            using var stream = new MemoryStream(answerXml);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersFromEntities = 0 });
            // Os scripts embutidos no arquivo dependem dos espaços e das quebras de linha.
            document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        }

        var root = document.Root!;
        if (root.Name != Ns + "unattend")
            throw new XmlException("o arquivo de resposta não tem a raiz 'unattend' esperada.");

        // Um disparo só: o trecho que o gerador de Unattend embute rodaria o "collection apply" em paralelo.
        foreach (var file in root.Descendants().Where(e => e.Name.LocalName == "File" && !e.HasElements).ToList())
        {
            if (file.Value.Contains(ProvisioningMediaLayout.AnswerFileScriptMarker, StringComparison.Ordinal))
                file.Value = GeneratedSnippet().Replace(file.Value.ReplaceLineEndings("\n"), "# WinProvision: the installation media runs this step.");
        }

        // O arquivo pode repetir o passe oobeSystem; um segundo Shell-Setup no mesmo passe é inválido.
        var passes = root.Elements(Ns + "settings").Where(e => (string?)e.Attribute("pass") == "oobeSystem").ToList();
        var components = passes.Elements(Ns + "component").Where(e => (string?)e.Attribute("name") == Component
            && string.Equals((string?)e.Attribute("processorArchitecture"), "amd64", StringComparison.OrdinalIgnoreCase)).ToList();

        if (!components.Descendants(Ns + "CommandLine").Any(e => e.Value.Contains(ScriptName, StringComparison.OrdinalIgnoreCase)))
        {
            var component = components.FirstOrDefault(e => e.Element(Ns + "FirstLogonCommands") is not null) ?? components.FirstOrDefault();
            if (component is null)
            {
                var settings = passes.FirstOrDefault();
                if (settings is null)
                {
                    settings = new XElement(Ns + "settings", new XAttribute("pass", "oobeSystem"));
                    if (root.Elements(Ns + "settings").LastOrDefault() is { } last)
                        last.AddAfterSelf(settings);
                    else
                        root.AddFirst(settings);
                }

                component = new XElement(Ns + "component",
                    new XAttribute("name", Component),
                    new XAttribute("processorArchitecture", "amd64"),
                    new XAttribute("publicKeyToken", "31bf3856ad364e35"),
                    new XAttribute("language", "neutral"),
                    new XAttribute("versionScope", "nonSxS"));
                settings.Add(component);
                components.Add(component);
            }

            var commands = component.Element(Ns + "FirstLogonCommands");
            if (commands is null)
            {
                commands = new XElement(Ns + "FirstLogonCommands");
                component.Add(commands);
            }

            // Order vai de 1 a 500: o do WinProvision é o 1 e os demais seguem sem repetir, na ordem que tinham.
            // https://learn.microsoft.com/windows-hardware/customize/desktop/unattend/microsoft-windows-shell-setup-firstlogoncommands-synchronouscommand-order
            var next = 2;
            foreach (var command in components.Elements(Ns + "FirstLogonCommands").Elements(Ns + "SynchronousCommand")
                .OrderBy(e => int.TryParse((string?)e.Element(Ns + "Order"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : int.MaxValue)
                .ToList())
            {
                command.SetElementValue(Ns + "Order", next++);
            }

            commands.AddFirst(FirstRunCommand(1, "FirstLogon"));
            // Depois de todos os outros: apagar antes poderia impedir o Windows de ler os comandos seguintes.
            commands.Add(FirstRunCommand(next, "Cleanup"));
        }

        // O arquivo é regravado em UTF-8, seja qual for a codificação declarada na origem.
        return "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + root.ToString(SaveOptions.DisableFormatting);
    }

    private static XElement FirstRunCommand(int order, string phase) => new(Ns + "SynchronousCommand",
        new XAttribute(XNamespace.Xmlns + "wcm", Wcm.NamespaceName),
        new XAttribute(Wcm + "action", "add"),
        new XElement(Ns + "Order", order.ToString(CultureInfo.InvariantCulture)),
        new XElement(Ns + "CommandLine",
            $"powershell.exe -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File {InstalledScript} -Phase {phase}"));

    [GeneratedRegex(ProvisioningMediaLayout.AnswerFileScriptMarker + @"\n.*?Out-File -FilePath \$log[^\n]*;", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex GeneratedSnippet();

    /// <summary>O script que os gatilhos rodam. O arquivo de trava impede duas instalações ao mesmo tempo.</summary>
    internal static string BuildScript() => $$"""
        param([ValidateSet('SetupComplete', 'FirstLogon', 'Apply', 'Cleanup', 'Startup', 'AwaitAdministrator', 'Message', 'RestoreStart')][string]$Phase = 'FirstLogon', [switch]$FromStartup, [string]$Message, [int]$Icon)
        $ProgressPreference = 'SilentlyContinue';
        # Deny-only groups are claims too: an administrator without elevation is still one.
        function Test-Administrator { [bool]([Security.Principal.WindowsIdentity]::GetCurrent().Claims | Where-Object Value -eq 'S-1-5-32-544') }
        function Show-Popup([string]$Text, [int]$Kind) {
            $null = (New-Object -ComObject WScript.Shell).Popup($Text, 0, 'WinProvision Store', $Kind -bor 0x40000);
        }
        # A popup waits for a click. Inside the first logon commands it would hold the logon behind the animation, where
        # nobody sees it: another process shows it once the desktop is up.
        function Show-FirstRunMessage([string]$English, [string]$Portuguese, [int]$Kind) {
            $text = if ((Get-UICulture).Name -like 'pt*') { $Portuguese } else { $English };
            if ($Phase -ne 'FirstLogon' -or $FromStartup) { Show-Popup $text $Kind; return }
            $encoded = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($text));
            try {
                Start-Process -FilePath "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -WindowStyle Hidden -ErrorAction Stop `
                    -ArgumentList "-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Phase Message -Message $encoded -Icon $Kind";
            }
            catch { Write-FirstRunLog "Could not show the message: $_" }
        }
        $waiting = "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\StartUp\{{AwaitAdministratorName}}";
        try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false } catch {}
        $folder = "$env:SystemDrive\{{ProvisioningMediaLayout.InstalledAppRelativeFolder}}";
        $logs = "$env:ProgramData\WinProvision\Logs";
        New-Item -ItemType Directory -Force -Path $logs | Out-Null;
        $log = Join-Path $logs 'first-run.log';
        $exe = Join-Path "$env:ProgramFiles\WinProvision Store" 'winprovision.exe';
        $app = Join-Path "$env:ProgramFiles\WinProvision Store" 'WinProvision.Gui.exe';
        $firstLogonDone = Join-Path $logs 'first-logon.done';

        $thisLogon = '{{LogonMarkerKey}}';
        # Once per logon: the first logon commands, even when they already failed, are this logon's attempt.
        if ($Phase -eq 'FirstLogon') {
            try { [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($thisLogon, $true, [Microsoft.Win32.RegistryOptions]::Volatile).Dispose() }
            catch {}
        }

        # Runs at every logon until the app is installed. It only asks an administrator, and only once per logon.
        if ($Phase -eq 'AwaitAdministrator') {
            if (-not (Test-Administrator)) { return }
            # The system may run the Startup folder while the first logon commands are still working.
            Start-Sleep -Seconds 30;
            if (Test-Path -LiteralPath $exe) { return }
            if ($key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($thisLogon)) { $key.Dispose(); return }
            try { [Threading.Mutex]::OpenExisting('{{ProvisioningMediaLayout.FirstRunRunningName}}').Dispose(); return }
            catch [Threading.WaitHandleCannotBeOpenedException] {}
            catch { return }
            Show-FirstRunMessage "WinProvision Store is not installed yet.`nConfirm the next window to continue the setup of this computer." "O WinProvision Store ainda não foi instalado.`nConfirme a próxima janela para continuar a preparação deste computador." 0x40;
            try {
                Start-Process -FilePath "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -Verb RunAs -WindowStyle Hidden -ErrorAction Stop `
                    -ArgumentList "-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Phase FirstLogon -FromStartup";
            }
            catch {
                $own = "$env:LOCALAPPDATA\WinProvision\Logs";
                $null = New-Item -ItemType Directory -Force -Path $own -ErrorAction SilentlyContinue;
                "$(Get-Date -Format s) [$Phase] Elevation was not granted; it is asked again at the next logon: $_" |
                    Out-File -FilePath (Join-Path $own 'first-run.log') -Append -Encoding utf8;
            }
            return
        }

        # Exists while this script runs: the setup screen waits for it before restarting or signing out. A message on
        # screen is not work to wait for.
        if ($Phase -notin 'Message', 'RestoreStart') { $running = New-Object System.Threading.Mutex($false, '{{ProvisioningMediaLayout.FirstRunRunningName}}') }

        # SetupComplete (SYSTEM) creates the log and a standard account can only read it: that account gets its own.
        try { [IO.File]::Open($log, 'Append', 'Write', 'ReadWrite').Dispose() }
        catch {
            $log = Join-Path "$env:LOCALAPPDATA\WinProvision\Logs" 'first-run.log';
            $null = New-Item -ItemType Directory -Force -Path (Split-Path -Parent $log) -ErrorAction SilentlyContinue;
        }

        # A log that cannot be written never stops the work: a failing Out-File in a pipeline keeps the program from running.
        function Add-FirstRunLog([string]$Line) {
            try { $Line | Out-File -FilePath $log -Append -Encoding utf8 -ErrorAction Stop } catch {}
        }
        function Write-FirstRunLog([string]$Text) { Add-FirstRunLog "$(Get-Date -Format s) [$Phase] $Text" }

        # Tells the startup cleanup that the first logon no longer needs the answer file.
        function Set-FirstLogonDone {
            if ($Phase -ne 'FirstLogon') { return }
            # A standard account may have left a link with this name: it is removed, never written through.
            Remove-Item -LiteralPath $firstLogonDone -Force -ErrorAction SilentlyContinue;
            Set-Content -LiteralPath $firstLogonDone -Value (Get-Date -Format s) -ErrorAction SilentlyContinue;
        }

        # Created on the media. The setup screen holds "Restart" and "Sign out" while it exists: the answer file may still have
        # commands running, ending with Cleanup. The Startup folder trigger has no command after it.
        $pending = Join-Path $PSScriptRoot '{{ProvisioningMediaLayout.FirstRunPendingName}}';
        if ($Phase -eq 'FirstLogon' -and $FromStartup) { Remove-Item -LiteralPath $pending -Force -ErrorAction SilentlyContinue }

        # Cached copies of the answer file. They carry passwords and the Wi-Fi key.
        $answers = @("$env:SystemRoot\Panther\unattend.xml", "$env:SystemRoot\Panther\unattend-original.xml", "$env:SystemRoot\Panther\Unattend\unattend.xml",
            "$env:SystemRoot\System32\Sysprep\unattend.xml", "$env:SystemDrive\unattend.xml", "$env:SystemDrive\autounattend.xml");

        # Later FirstLogonCommands are in the same files, so only the secrets go now; the last command deletes the files.
        function Clear-AnswerFileSecrets([string[]]$Paths) {
            foreach ($path in $Paths) {
                if (-not (Test-Path -LiteralPath $path)) { continue }
                try {
                    $xml = New-Object System.Xml.XmlDocument;
                    $xml.XmlResolver = $null;
                    $xml.PreserveWhitespace = $true;
                    $xml.Load($path);
                    $secrets = $xml.SelectNodes("//*[local-name()='Password' or local-name()='AdministratorPassword' or local-name()='ProductKey' or local-name()='Credentials' or (local-name()='File' and contains(@path,'Wifi.xml'))]");
                    foreach ($node in @($secrets)) { $null = $node.ParentNode.RemoveChild($node) }
                    $xml.Save($path);
                }
                catch {
                    # Nothing to keep in a file that cannot be read back.
                    Write-FirstRunLog "Could not clear the secrets of ${path}, deleting it: $_";
                    Remove-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue;
                }
            }
        }

        # The value that keeps Start closed goes away after the first logon. The marker says the media created it.
        $startMarker = Join-Path $PSScriptRoot '{{StartMarkerFileName}}';
        $startTask = '{{RestoreStartTaskName}}';
        function Remove-UserStartSetting {
            try {
                if (Get-ItemProperty -LiteralPath "HKCU:\{{StartShownKey}}" -Name '{{StartShownValue}}' -ErrorAction SilentlyContinue) {
                    Remove-ItemProperty -LiteralPath "HKCU:\{{StartShownKey}}" -Name '{{StartShownValue}}' -ErrorAction Stop;
                }
                return $true
            }
            catch { Write-FirstRunLog "Could not remove {{StartShownValue}} from this account: $_"; return $false }
        }
        function Remove-DefaultStartSetting {
            & reg.exe load '{{DefaultHiveMount}}' "$env:SystemDrive\Users\Default\NTUSER.DAT" 2>&1 | Out-Null;
            if ($LASTEXITCODE -ne 0) { Write-FirstRunLog 'Could not load the Default profile.'; return $false }
            $removed = $false;
            $unloaded = $false;
            try {
                & reg.exe query '{{DefaultHiveMount}}\{{StartShownKey}}' /v '{{StartShownValue}}' 2>&1 | Out-Null;
                if ($LASTEXITCODE -ne 0) { $removed = $true }
                else {
                    & reg.exe delete '{{DefaultHiveMount}}\{{StartShownKey}}' /v '{{StartShownValue}}' /f 2>&1 | Out-Null;
                    $removed = $LASTEXITCODE -eq 0;
                    if (-not $removed) { Write-FirstRunLog 'Could not remove {{StartShownValue}} from the Default profile.' }
                }
            }
            finally {
                for ($try = 0; $try -lt 10 -and -not $unloaded; $try++) {
                    [GC]::Collect(); [GC]::WaitForPendingFinalizers();
                    & reg.exe unload '{{DefaultHiveMount}}' 2>&1 | Out-Null;
                    $unloaded = $LASTEXITCODE -eq 0;
                    if (-not $unloaded) { Start-Sleep -Milliseconds 500 }
                }
                if (-not $unloaded) { Write-FirstRunLog 'Could not unload the Default profile.' }
            }
            return ($removed -and $unloaded)
        }

        if ($Phase -eq 'Startup') {
            Clear-AnswerFileSecrets $answers
            # This task can fire while the first logon is still running its commands. The files go only when the FirstLogon
            # phase ended before this boot, or when someone had already signed in before it (an interrupted logon).
            # A mark left during this boot does not count: the later commands may still be running.
            $boot = (Get-CimInstance Win32_OperatingSystem -ErrorAction SilentlyContinue).LastBootUpTime;
            $done = Get-Item -LiteralPath $firstLogonDone -Force -ErrorAction SilentlyContinue;
            if (-not ($done -and $done.LastWriteTime -lt $boot)) {
                $earlier = Get-CimInstance Win32_UserProfile -Filter 'Special = False' -ErrorAction SilentlyContinue |
                    Where-Object { $_.LocalPath -notlike '*\defaultuser*' } |
                    Where-Object { $item = Get-Item -LiteralPath $_.LocalPath -Force -ErrorAction SilentlyContinue; $item -and $item.CreationTime -lt $boot };
                if (-not $earlier) { return }
            }
        }
        # As SYSTEM only the Default profile is within reach: the account is handled by its own task.
        if ($Phase -eq 'Startup' -and (Test-Path -LiteralPath $startMarker)) { $null = Remove-DefaultStartSetting }
        if ($Phase -in 'Cleanup', 'Startup') {
            Write-FirstRunLog 'Cleanup started.';
            Remove-Item -LiteralPath $pending -Force -ErrorAction SilentlyContinue;
            foreach ($path in $answers) { Remove-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue }
            Unregister-ScheduledTask -TaskName '{{CleanupTaskName}}' -Confirm:$false -ErrorAction SilentlyContinue;
            Write-FirstRunLog 'Cleanup finished.';
            return
        }

        # The setup screen needs the desktop: the first logon animation covers it until the first logon commands end.
        # Explorer alone is not enough, so the pending file (removed by the last command) and the animation count too.
        # A pending file that stays with the desktop already up is not waited for long: no Cleanup may be coming.
        function Wait-Desktop([int]$Attempts = 180, [int]$Seconds = 5, [int]$PendingAttempts = 24) {
            $session = [Diagnostics.Process]::GetCurrentProcess().SessionId;
            $held = 0;
            for ($i = 0; $i -lt $Attempts; $i++) {
                $mine = @(Get-Process -Name explorer, FirstLogonAnim -ErrorAction SilentlyContinue | Where-Object SessionId -eq $session | ForEach-Object ProcessName);
                if ($mine -contains 'explorer' -and $mine -notcontains 'FirstLogonAnim') {
                    if (-not (Test-Path -LiteralPath $pending)) {
                        Start-Sleep -Seconds 10;
                        return
                    }
                    if (++$held -ge $PendingAttempts) {
                        Write-FirstRunLog 'The first logon commands did not report their end; going on.';
                        return
                    }
                }
                Start-Sleep -Seconds $Seconds;
            }
            Write-FirstRunLog 'The desktop did not show up in time; going on.';
        }

        if ($Phase -eq 'Message') {
            Wait-Desktop;
            Show-Popup ([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($Message))) $Icon;
            return
        }

        function Invoke-FirstRunApply {
            $content = @('{{ProvisioningMediaLayout.ProfileFileName}}', '{{ProvisioningMediaLayout.OfflineCollectionFileName}}', '{{ProvisioningMediaLayout.OnlineCollectionFileName}}', '{{ProvisioningMediaLayout.OfficeXmlFileName}}') |
                Where-Object { Test-Path -LiteralPath (Join-Path $folder $_) };
            if ($content) {
                $since = (Get-Date).ToUniversalTime().AddSeconds(-5);
                $screenShown = $false;
                & $exe collection apply $folder --yes --new-users --setup-screen 2>&1 | ForEach-Object {
                    if ("$_" -eq '{{ProvisioningMediaLayout.SetupScreenShownMarker}}') { $screenShown = $true }
                    Add-FirstRunLog "$_"
                };
                $code = $LASTEXITCODE;
                Write-FirstRunLog "collection apply exit code: $code";
                if ($code -eq 5 -and -not (Test-Administrator)) {
                    $armed = Get-Item -LiteralPath "$env:SystemRoot\Setup\Scripts\{{ProvisioningMediaLayout.CollectionResumeFolderName}}\{{ProvisioningMediaLayout.ResumeArmedFileName}}" -ErrorAction SilentlyContinue;
                    if ($armed -and $armed.LastWriteTimeUtc -ge $since) {
                        $english = "This account is not an administrator.`nSign in as an administrator: the setup continues by itself.";
                        $portuguese = "Esta conta não é administradora.`nEntre com um administrador: a preparação continua sozinha.";
                    }
                    else {
                        $english = "This account is not an administrator and nothing was installed.`nSign in as an administrator and apply $folder in WinProvision Store > Provisioning > Programs.";
                        $portuguese = "Esta conta não é administradora e nada foi instalado.`nEntre com um administrador e aplique $folder em WinProvision Store > Provisionamento > Programas.";
                    }
                    # The setup screen already says it; the popup is only for when the screen did not open.
                    if (-not $screenShown) {
                        Show-FirstRunMessage $english $portuguese 0x30;
                    }
                }
            }

            # Done: a restart while the app opens must not apply everything again.
            Remove-ApplyTask;

            # A scheduled task with limited rights opens the app without the administrator token, even before the shell is ready.
            try {
                $user = [Security.Principal.WindowsIdentity]::GetCurrent().Name;
                $null = Register-ScheduledTask -Force -ErrorAction Stop -TaskName '{{OpenTaskName}}' `
                    -Action (New-ScheduledTaskAction -Execute $app) `
                    -Principal (New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Limited) `
                    -Settings (New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero));
                Start-ScheduledTask -TaskName '{{OpenTaskName}}' -ErrorAction Stop;
                Start-Sleep -Seconds 10;
                Unregister-ScheduledTask -TaskName '{{OpenTaskName}}' -Confirm:$false;
            }
            catch { Write-FirstRunLog "Could not open the app: $_" }
        }

        $applyTask = '{{ApplyTaskName}}';
        $applyAttempts = Join-Path $PSScriptRoot '{{ApplyAttemptsFileName}}';
        function Remove-ApplyTask {
            Unregister-ScheduledTask -TaskName $applyTask -Confirm:$false -ErrorAction SilentlyContinue;
            Remove-Item -LiteralPath $applyAttempts -Force -ErrorAction SilentlyContinue;
        }

        # Runs in the task, and again at the next logon when a restart interrupted it.
        if ($Phase -eq 'Apply') {
            # A file cut short by a power loss counts as never started instead of failing the task at every logon.
            # The CLI removes this task when it registers its own retake, so a restart after that is the retake's job.
            $started = 0;
            $null = [int]::TryParse("$(Get-Content -LiteralPath $applyAttempts -ErrorAction SilentlyContinue)", [ref]$started);
            $count = 1 + $started;
            Set-Content -LiteralPath $applyAttempts -Value $count -ErrorAction SilentlyContinue;
            if ($count -gt 3) {
                Write-FirstRunLog 'The setup was interrupted three times; it is not started again.';
                Remove-ApplyTask;
                return
            }
            Wait-Desktop;
            Invoke-FirstRunApply;
            return
        }

        # Start reads the value when the desktop first shows: it goes away only after that, whatever happens to the setup.
        if ($Phase -eq 'RestoreStart') {
            if (-not (Test-Path -LiteralPath $startMarker)) { return }
            Wait-Desktop -Attempts 2160 -PendingAttempts 720;
            Start-Sleep -Seconds 60;
            # "collection apply --new-users" loads the same Default profile: whoever applies holds this mutex.
            for ($i = 0; $i -lt 2160; $i++) {
                try { [Threading.Mutex]::OpenExisting('{{ProvisioningMediaLayout.FirstRunRunningName}}').Dispose() }
                catch [Threading.WaitHandleCannotBeOpenedException] { break }
                catch {}
                Start-Sleep -Seconds 5;
            }
            $done = Remove-UserStartSetting;
            # A standard account cannot change the Default profile: the marker stays for an administrator.
            if (Test-Administrator) {
                if ((Remove-DefaultStartSetting) -and $done) { Remove-Item -LiteralPath $startMarker -Force -ErrorAction SilentlyContinue }
                else { return }
            }
            Unregister-ScheduledTask -TaskName $startTask -Confirm:$false -ErrorAction SilentlyContinue;
            return
        }

        # Before the desktop: the network discovery question would cover the setup screen.
        if ($Phase -in 'SetupComplete', 'FirstLogon') {
            try { if (-not (Test-Path -LiteralPath '{{NetworkPromptOffKey}}')) { $null = New-Item -Path '{{NetworkPromptOffKey}}' -Force -ErrorAction Stop } }
            catch { Write-FirstRunLog "Could not turn off the network discovery question: $_" }
        }

        # An interrupted or non-elevated logon never reaches the last command: a later startup finishes the cleanup.
        try {
            $null = Register-ScheduledTask -Force -ErrorAction Stop -TaskName '{{CleanupTaskName}}' `
                -Action (New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Phase Startup") `
                -Trigger (New-ScheduledTaskTrigger -AtStartup) `
                -Principal (New-ScheduledTaskPrincipal -UserId 'S-1-5-18' -LogonType ServiceAccount -RunLevel Highest) `
                -Settings (New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries);
        }
        catch { Write-FirstRunLog "Could not schedule the answer file cleanup: $_" }
        if ($Phase -eq 'FirstLogon') { Clear-AnswerFileSecrets $answers }

        # Before anything that may fail. The logon trigger covers a restart before the desktop.
        if ($Phase -eq 'FirstLogon' -and (Test-Path -LiteralPath $startMarker)) {
            $arguments = "-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Phase RestoreStart";
            $restoring = $false;
            if (Test-Administrator) {
                try {
                    $user = [Security.Principal.WindowsIdentity]::GetCurrent().Name;
                    $null = Register-ScheduledTask -Force -ErrorAction Stop -TaskName $startTask `
                        -Action (New-ScheduledTaskAction -Execute 'powershell.exe' -Argument $arguments) `
                        -Trigger (New-ScheduledTaskTrigger -AtLogOn -User $user) `
                        -Principal (New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Highest) `
                        -Settings (New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew -ExecutionTimeLimit ([TimeSpan]::Zero));
                    Start-ScheduledTask -TaskName $startTask -ErrorAction Stop;
                    $restoring = $true;
                }
                catch { Write-FirstRunLog "Could not schedule the Start menu restore: $_" }
            }
            if (-not $restoring) {
                try {
                    Start-Process -FilePath "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -WindowStyle Hidden -ErrorAction Stop `
                        -ArgumentList $arguments;
                }
                catch { Write-FirstRunLog "Could not start the Start menu restore: $_" }
            }
        }

        function Install-WinProvision {
            if (Test-Path -LiteralPath $exe) { return $true }
            $msi = Get-ChildItem -LiteralPath $folder -Filter '{{ProvisioningMediaLayout.InstallerSearchPattern}}' -File -ErrorAction SilentlyContinue |
                Sort-Object LastWriteTime -Descending | Select-Object -First 1;
            if (-not $msi) { Write-FirstRunLog "Installer not found in $folder."; return $false }
            $msiLog = Join-Path $logs "first-run-msi-$Phase.log";
            foreach ($attempt in 1..20) {
                $process = Start-Process msiexec.exe -Wait -PassThru -ArgumentList @('/i', "`"$($msi.FullName)`"", '/qn', '/norestart', '/l*v', "`"$msiLog`"");
                Write-FirstRunLog "msiexec exit code: $($process.ExitCode) (log: $msiLog)";
                if ($process.ExitCode -ne 1618) { break }
                Start-Sleep -Seconds 30;
            }
            return ($process.ExitCode -in 0, 1641, 3010) -and (Test-Path -LiteralPath $exe)
        }

        function Open-FirstRunLock([string]$Path, [int]$Attempts = 360, [int]$Seconds = 10) {
            for ($i = 0; $i -lt $Attempts; $i++) {
                try { return [IO.File]::Open($Path, 'OpenOrCreate', 'Read', 'None') }
                catch {
                    # 32 and 33: the other trigger holds the file. Nothing else goes away by waiting.
                    if (($_.Exception.GetBaseException().HResult -band 0xFFFF) -notin 32, 33) { Write-FirstRunLog "No lock: $_"; return $null }
                    Start-Sleep -Seconds $Seconds;
                }
            }
            return $null
        }
        # A standard account cannot install: the Startup folder trigger waits for an administrator.
        if ($Phase -eq 'FirstLogon' -and -not (Test-Path -LiteralPath $exe) -and -not (Test-Administrator) -and (Test-Path -LiteralPath $waiting)) {
            Write-FirstRunLog 'This account is not an administrator: the installation waits for one.';
            Set-FirstLogonDone;
            # A message that waits for a click: another session must not take this run as still working.
            $running.Dispose();
            Show-FirstRunMessage "Nothing was installed yet: this account is not an administrator.`nSign in as an administrator: the setup continues." "Nada foi instalado ainda: esta conta não é administradora.`nEntre com um administrador: a preparação continua." 0x30;
            exit 5
        }

        $lock = Open-FirstRunLock (Join-Path $PSScriptRoot 'WinProvisionFirstRun.lock');
        $installed = $false;
        try { $installed = Install-WinProvision }
        catch { Write-FirstRunLog "Install failed: $_" }
        finally { if ($lock) { $lock.Dispose() } }
        if ($installed) { Remove-Item -LiteralPath $waiting -Force -ErrorAction SilentlyContinue }
        elseif ($Phase -eq 'FirstLogon' -and (Test-Path -LiteralPath $waiting) -and (Test-Administrator)) {
            # An installer that keeps failing, or that is not there, would ask for elevation at every logon.
            $failures = Join-Path $PSScriptRoot 'WinProvisionFirstRun.failures';
            $count = 1 + [int](Get-Content -LiteralPath $failures -ErrorAction SilentlyContinue);
            Set-Content -LiteralPath $failures -Value $count -ErrorAction SilentlyContinue;
            $msi = Get-ChildItem -LiteralPath $folder -Filter '{{ProvisioningMediaLayout.InstallerSearchPattern}}' -File -ErrorAction SilentlyContinue;
            if (-not $msi -or $count -ge 3) {
                Remove-Item -LiteralPath $waiting -Force -ErrorAction SilentlyContinue;
                Write-FirstRunLog "The installation is not asked again at logon (failures: $count).";
            }
        }

        if ($Phase -eq 'SetupComplete') { return }

        if (-not $installed) {
            Write-FirstRunLog 'WinProvision was not installed.';
            Set-FirstLogonDone;
            # The message waits for a click: another session must not take this run as still working.
            $running.Dispose();
            Show-FirstRunMessage "WinProvision Store could not be installed.`nSee $log" "Não foi possível instalar o WinProvision Store.`nVeja $log" 0x10;
            exit 1
        }

        # Only schedules the apply: it has to run after this command returns. The task must be seen starting, or the apply
        # runs right here (standard account, another administrator's credentials, Task Scheduler refusing).
        $scheduled = $false;
        if (Test-Administrator) {
            try {
                Remove-Item -LiteralPath $applyAttempts -Force -ErrorAction SilentlyContinue;
                $user = [Security.Principal.WindowsIdentity]::GetCurrent().Name;
                $null = Register-ScheduledTask -Force -ErrorAction Stop -TaskName $applyTask `
                    -Action (New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Phase Apply") `
                    -Trigger (New-ScheduledTaskTrigger -AtLogOn -User $user) `
                    -Principal (New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Highest) `
                    -Settings (New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew -ExecutionTimeLimit ([TimeSpan]::Zero) -Priority 4);
                Start-ScheduledTask -TaskName $applyTask -ErrorAction Stop;
                for ($i = 0; $i -lt 120 -and -not $scheduled; $i++) {
                    $scheduled = Test-Path -LiteralPath $applyAttempts;
                    if (-not $scheduled) { Start-Sleep -Seconds 1 }
                }
            }
            catch { Write-FirstRunLog "Could not schedule the setup: $_" }
        }
        if (-not $scheduled) {
            # A task that is only late must not apply at the same time.
            Stop-ScheduledTask -TaskName $applyTask -ErrorAction SilentlyContinue;
            Remove-ApplyTask;
            Write-FirstRunLog 'Applying within the first logon.';
            Invoke-FirstRunApply;
        }
        Set-FirstLogonDone;
        """.ReplaceLineEndings("\r\n");
}
