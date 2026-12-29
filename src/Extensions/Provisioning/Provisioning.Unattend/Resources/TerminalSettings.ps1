# Ajusta o settings.json do Windows Terminal. Sem o Terminal instalado, tenta de novo quando houver rede ou logon.
param([switch] $Retry)
$task = 'WinProvision Terminal';
$wanted = Get-Content -LiteralPath "$PSScriptRoot\TerminalSettings.json" -Raw -Encoding UTF8 | ConvertFrom-Json;

function Set-Value($object, $name, $value) {
    $object | Add-Member -NotePropertyName $name -NotePropertyValue $value -Force;
}

function Get-Child($object, $name) {
    if ($null -eq $object.$name) { Set-Value $object $name ([pscustomobject]@{}) }
    return $object.$name;
}

$files = @(
    foreach ($package in 'Microsoft.WindowsTerminal_8wekyb3d8bbwe', 'Microsoft.WindowsTerminalPreview_8wekyb3d8bbwe') {
        if (Test-Path -LiteralPath "$env:LOCALAPPDATA\Packages\$package") { "$env:LOCALAPPDATA\Packages\$package\LocalState\settings.json" }
    }
);

if (-not $files) {
    if (-not $Retry) {
        $user = [Security.Principal.WindowsIdentity]::GetCurrent().Name;
        $connected = Get-CimClass -Namespace 'Root/Microsoft/Windows/TaskScheduler' -ClassName 'MSFT_TaskEventTrigger' | New-CimInstance -ClientOnly -Property @{ Enabled = $true; Subscription = '<QueryList><Query Id="0"><Select Path="Microsoft-Windows-NetworkProfile/Operational">*[System[EventID=10000]]</Select></Query></QueryList>' };
        $null = Register-ScheduledTask -Force -TaskName $task `
            -Action (New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Retry") `
            -Trigger @((New-ScheduledTaskTrigger -AtLogOn -User $user), $connected) `
            -Principal (New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Highest) `
            -Settings (New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew);
        'Windows Terminal is not installed yet; it will be configured later.';
    }
    return;
}

foreach ($file in $files) {
    try {
        $root = [pscustomobject]@{};
        if (Test-Path -LiteralPath $file) {
            $text = Get-Content -LiteralPath $file -Raw -Encoding UTF8;
            # O PowerShell 5.1 recusa comentários; textos entre aspas, como URLs, passam intactos.
            $text = [regex]::Replace("$text", '("(?:\\.|[^"\\])*")|//[^\r\n]*|/\*[\s\S]*?\*/', '$1');
            if ($text.Trim()) {
                $root = $text | ConvertFrom-Json -ErrorAction Stop;
                if (-not (Test-Path -LiteralPath "$file.bak")) { Copy-Item -LiteralPath $file -Destination "$file.bak" }
            }
        }

        if ($wanted.defaultProfile) {
            $id = switch ($wanted.defaultProfile) {
                'PowerShell' { '{574e775e-4f2a-5b96-ac1e-a2962a402336}' }
                'WindowsPowerShell' { '{61c54bbd-c2c6-5271-96e7-009a87ff44bf}' }
                'Cmd' { '{0caa0dad-35be-5f56-a8ff-afceeeaa6101}' }
                default { $_ }
            };
            Set-Value $root 'defaultProfile' $id;
        }

        if ($wanted.colorScheme -or $wanted.fontFace -or $wanted.fontSize) {
            $defaults = Get-Child (Get-Child $root 'profiles') 'defaults';
            if ($wanted.colorScheme) { Set-Value $defaults 'colorScheme' $wanted.colorScheme }
            if ($wanted.fontFace -or $wanted.fontSize) {
                $font = Get-Child $defaults 'font';
                if ($wanted.fontFace) { Set-Value $font 'face' $wanted.fontFace }
                if ($wanted.fontSize) { Set-Value $font 'size' $wanted.fontSize }
            }
        }

        $null = New-Item -ItemType Directory -Force -Path (Split-Path -Parent $file);
        [IO.File]::WriteAllText($file, (ConvertTo-Json $root -Depth 32));
    } catch {
        "Terminal settings were not changed: $_";
    }
}

if ($Retry) { Unregister-ScheduledTask -TaskName $task -Confirm:$false }
