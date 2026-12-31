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
/// no Server. Por isso o <c>FirstLogonCommands</c> instala o que faltar, aplica a pasta e abre o aplicativo. Sem arquivo de
/// resposta é criado um que só tem esses comandos, então o OOBE continua fazendo todas as perguntas.
/// </summary>
/// <remarks>
/// https://learn.microsoft.com/windows-hardware/manufacture/desktop/add-a-custom-script-to-windows-setup
/// https://learn.microsoft.com/windows-hardware/customize/desktop/unattend/microsoft-windows-shell-setup-firstlogoncommands
/// https://learn.microsoft.com/windows-hardware/manufacture/desktop/windows-setup-automation-overview
/// </remarks>
internal static partial class WinPeFirstRunHooks
{
    internal const string ScriptName = ProvisioningMediaLayout.FirstRunScriptName;
    internal const string OriginalSetupComplete = "SetupComplete.original.cmd";
    internal const string OpenTaskName = "WinProvision Open App";
    internal const string CleanupTaskName = ProvisioningMediaLayout.AnswerCleanupTaskName;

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

    /// <summary>O script que os dois gatilhos rodam. O arquivo de trava impede duas instalações ao mesmo tempo.</summary>
    internal static string BuildScript() => $$"""
        param([ValidateSet('SetupComplete', 'FirstLogon', 'Cleanup', 'Startup')][string]$Phase = 'FirstLogon')
        $ProgressPreference = 'SilentlyContinue';
        try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false } catch {}
        $folder = "$env:SystemDrive\{{ProvisioningMediaLayout.InstalledAppRelativeFolder}}";
        $logs = "$env:ProgramData\WinProvision\Logs";
        New-Item -ItemType Directory -Force -Path $logs | Out-Null;
        # Exists while this script runs: the setup screen waits for it before restarting or signing out.
        $running = New-Object System.Threading.Mutex($false, '{{ProvisioningMediaLayout.FirstRunRunningName}}');
        $log = Join-Path $logs 'first-run.log';
        $exe = Join-Path "$env:ProgramFiles\WinProvision Store" 'winprovision.exe';
        $app = Join-Path "$env:ProgramFiles\WinProvision Store" 'WinProvision.Gui.exe';
        $firstLogonDone = Join-Path $logs 'first-logon.done';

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
            if ($Phase -eq 'FirstLogon') { Set-Content -LiteralPath $firstLogonDone -Value (Get-Date -Format s) -ErrorAction SilentlyContinue }
        }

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

        if ($Phase -eq 'Startup') {
            Clear-AnswerFileSecrets $answers
            # This task can fire while the first logon is still running its commands. The files go only after the FirstLogon
            # phase ended, or when someone had already signed in before this boot (an interrupted logon).
            if (-not (Test-Path -LiteralPath $firstLogonDone)) {
                $boot = (Get-CimInstance Win32_OperatingSystem -ErrorAction SilentlyContinue).LastBootUpTime;
                $earlier = Get-CimInstance Win32_UserProfile -Filter 'Special = False' -ErrorAction SilentlyContinue |
                    Where-Object { $_.LocalPath -notlike '*\defaultuser*' } |
                    Where-Object { $item = Get-Item -LiteralPath $_.LocalPath -Force -ErrorAction SilentlyContinue; $item -and $item.CreationTime -lt $boot };
                if (-not $earlier) { return }
            }
        }
        if ($Phase -in 'Cleanup', 'Startup') {
            foreach ($path in $answers) { Remove-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue }
            Unregister-ScheduledTask -TaskName '{{CleanupTaskName}}' -Confirm:$false -ErrorAction SilentlyContinue;
            return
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
        $lock = Open-FirstRunLock (Join-Path $PSScriptRoot 'WinProvisionFirstRun.lock');
        $installed = $false;
        try { $installed = Install-WinProvision }
        catch { Write-FirstRunLog "Install failed: $_" }
        finally { if ($lock) { $lock.Dispose() } }

        if ($Phase -eq 'SetupComplete') { return }

        if (-not $installed) {
            Write-FirstRunLog 'WinProvision was not installed.';
            Set-FirstLogonDone;
            $message = "WinProvision Store could not be installed.`nSee $log";
            if ((Get-UICulture).Name -like 'pt*') { $message = "Não foi possível instalar o WinProvision Store.`nVeja $log" }
            $null = (New-Object -ComObject WScript.Shell).Popup($message, 0, 'WinProvision Store', 0x10 -bor 0x40000);
            exit 1
        }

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
            # Deny-only groups are claims too: an administrator without elevation is still one.
            if ($code -eq 5 -and -not ([Security.Principal.WindowsIdentity]::GetCurrent().Claims | Where-Object Value -eq 'S-1-5-32-544')) {
                $armed = Get-Item -LiteralPath "$env:SystemRoot\Setup\Scripts\{{ProvisioningMediaLayout.CollectionResumeFolderName}}\{{ProvisioningMediaLayout.ResumeArmedFileName}}" -ErrorAction SilentlyContinue;
                $pt = (Get-UICulture).Name -like 'pt*';
                if ($armed -and $armed.LastWriteTimeUtc -ge $since) {
                    $message = "This account is not an administrator.`nSign in as an administrator: the setup continues by itself.";
                    if ($pt) { $message = "Esta conta não é administradora.`nEntre com um administrador: a preparação continua sozinha." }
                }
                else {
                    $message = "This account is not an administrator and nothing was installed.`nSign in as an administrator and apply $folder in WinProvision Store > Provisioning > Programs.";
                    if ($pt) { $message = "Esta conta não é administradora e nada foi instalado.`nEntre com um administrador e aplique $folder em WinProvision Store > Provisionamento > Programas." }
                }
                # The setup screen already says it; the popup is only for when the screen did not open.
                if (-not $screenShown) {
                    $null = (New-Object -ComObject WScript.Shell).Popup($message, 0, 'WinProvision Store', 0x30 -bor 0x40000);
                }
            }
        }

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
        Set-FirstLogonDone;
        """.ReplaceLineEndings("\r\n");
}
