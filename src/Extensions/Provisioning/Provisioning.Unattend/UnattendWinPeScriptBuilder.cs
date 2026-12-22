// Adaptado de unattend-generator (modifier/Disk.cs, CommandBuilder e EchoProcessor).
// Copyright (c) 2024-2026 Christoph Schneegans. MIT License.
using System.Globalization;
using System.Text;

namespace WinProvision.Providers.Provisioning.Unattend;

public sealed class UnattendException(string message) : Exception(message);

/// <summary>Gera o <c>pe.cmd</c> que substitui o Setup no Windows PE: diskpart, DISM e bcdboot.</summary>
public static class UnattendWinPeScriptBuilder
{
    public const string PeScriptPath = @"X:\pe.cmd";

    /// <summary>Limite de <c>RunSynchronousCommand/Path</c> usado ao recriar o script dentro do PE.</summary>
    public const int MaxCommandLength = 255;

    private const string DiskpartScriptPath = @"X:\diskpart.txt";
    private const string CheckScriptPath = @"X:\check.txt";
    private const string CheckOutputPath = @"X:\check.out";
    private static readonly string[] RecoveryMarkers = ["SET ID=27", "LABEL=\"Recovery\"", "de94bba4-06d1-4d40-a16a-bfd50179d6ac"];

    /// <summary>Passos do diskpart. <paramref name="target"/> é o índice do disco ou <c>%TARGET_DISK%</c>.</summary>
    public static IReadOnlyList<string> BuildDiskpartScript(UnattendDiskSection disk, UnattendPartitionLayout layout, string target)
    {
        ArgumentNullException.ThrowIfNull(disk);
        var recovery = disk.Recovery == UnattendRecoveryMode.Partition;
        var mbr = layout == UnattendPartitionLayout.Mbr;
        var lines = new List<string> { $"SELECT DISK={target}", "CLEAN" };

        if (mbr)
        {
            lines.Add(Invariant($"CREATE PARTITION PRIMARY SIZE={disk.SystemPartitionMb}"));
            lines.Add("FORMAT QUICK FS=NTFS LABEL=\"System\"");
            lines.Add("ASSIGN LETTER=S");
            lines.Add("ACTIVE");
        }
        else
        {
            lines.Add("CONVERT GPT");
            lines.Add(Invariant($"CREATE PARTITION EFI SIZE={disk.SystemPartitionMb}"));
            lines.Add("FORMAT QUICK FS=FAT32 LABEL=\"System\"");
            lines.Add("ASSIGN LETTER=S");
            lines.Add("CREATE PARTITION MSR SIZE=16");
        }

        lines.Add("CREATE PARTITION PRIMARY");
        if (recovery)
            lines.Add(Invariant($"SHRINK MINIMUM={disk.RecoveryPartitionMb}"));
        lines.Add("FORMAT QUICK FS=NTFS LABEL=\"Windows\"");
        lines.Add("ASSIGN LETTER=W");

        if (recovery)
        {
            lines.Add("CREATE PARTITION PRIMARY");
            lines.Add("FORMAT QUICK FS=NTFS LABEL=\"Recovery\"");
            lines.Add("ASSIGN LETTER=R");
            if (mbr)
            {
                lines.Add("SET ID=27");
            }
            else
            {
                lines.Add("SET ID=\"de94bba4-06d1-4d40-a16a-bfd50179d6ac\"");
                lines.Add("GPT ATTRIBUTES=0x8000000000000001");
            }
        }

        return lines;
    }

    /// <summary>Há filtro de segurança que exige inspecionar o disco via diskpart antes de apagá-lo.</summary>
    public static bool NeedsTargetDiskScript(UnattendDiskSection disk)
    {
        ArgumentNullException.ThrowIfNull(disk);
        return disk.RequireEmptyDisk || disk.OnlySataNvmeScsi || disk.OnlyFixedDisk;
    }

    private static List<string> BuildCheckDiskScript(string target) =>
    [
        $"SELECT DISK={target}",
        "DETAIL DISK",
        "LIST PARTITION",
    ];

    /// <summary>Linhas do <c>pe.cmd</c> para o modo de script automático.</summary>
    public static IReadOnlyList<string> Build(UnattendPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var general = plan.General;
        var disk = plan.DiskAndPe;
        var virtIo = plan.AccountsAndNetwork.VirtIoGuestTools;
        var s = new StringBuilder();

        void Line(string text) => s.Append(text).Append('\n');
        void Block(string text) => Line(text.ReplaceLineEndings("\n"));
        void Embed(string path, IEnumerable<string> lines, bool escape)
        {
            Line($">{path} (");
            foreach (var line in Echo(lines, escape))
                Line($"    {line}");
            Line(")");
        }

        Line("@echo off");
        if (general.DisplayLanguage.Length > 0 && general.Keyboards.Count > 0)
        {
            Line("call :print \"Setting keyboard layout for PE session\"");
            Line($"wpeutil.exe SetKeyboardLayout {general.Keyboards[0]}");
        }

        Block("""
            for %%d in (C D E F G H I J K L M N O P Q T U V X Y Z) do (
                if exist %%d:\autounattend.xml set "XML_FILE=%%d:\autounattend.xml"
                if exist %%d:\$OEM$ set "OEM_FOLDER=%%d:\$OEM$"
                if exist %%d:\$WinPEDriver$ set "PEDRIVERS_FOLDER=%%d:\$WinPEDriver$"
                if exist %%d:\$WinPEPackage$ set "MSU_FOLDER=%%d:\$WinPEPackage$"
            """);
        if (virtIo)
            Line("    if exist %%d:\\virtio-win-guest-tools.exe set \"VIRTIO_DRIVE=%%d:\"");
        Block("""
            )
            for /f "tokens=3" %%t in ('reg.exe query HKLM\System\Setup /v UnattendFile 2^>nul') do ( if exist %%t set "XML_FILE=%%t" )
            if not defined XML_FILE call :fail "Could not locate autounattend.xml."
            for %%f in ("%XML_FILE%") do call :find_image %%~df
            for %%d in (C D E F G H I J K L M N O P Q T U V X Y Z) do call :find_image %%d:
            if not defined IMAGE_FILE call :fail "Could not locate install.wim, install.esd or install.swm."
            set "OS_VERSION=11"
            for /f "tokens=3 delims=." %%v in ('ver') do (
                if %%v LSS 20000 set "OS_VERSION=10"
            )
            if defined PEDRIVERS_FOLDER (
                call :print "Loading drivers from %PEDRIVERS_FOLDER%"
                for /R %PEDRIVERS_FOLDER% %%f IN (*.inf) do drvload.exe "%%f"
            )
            """);
        if (virtIo)
        {
            Block("""
                if defined VIRTIO_DRIVE (
                    call :print "Loading VirtIO drivers from %VIRTIO_DRIVE%"
                    drvload.exe "%VIRTIO_DRIVE%\vioscsi\w%OS_VERSION%\%PROCESSOR_ARCHITECTURE%\vioscsi.inf"
                    drvload.exe "%VIRTIO_DRIVE%\viostor\w%OS_VERSION%\%PROCESSOR_ARCHITECTURE%\viostor.inf"
                    drvload.exe "%VIRTIO_DRIVE%\NetKVM\w%OS_VERSION%\%PROCESSOR_ARCHITECTURE%\netkvm.inf"
                )
                """);
        }

        AppendExtraDrivers(Line, disk.DriverPaths, offlineImage: false);

        var custom = disk.CustomDiskpartScript.Trim().Length > 0;
        var ask = !custom && disk.AskTargetDisk;
        var target = ask ? "%TARGET_DISK%" : Invariant($"{disk.DiskIndex}");

        // Letras de onde vieram a resposta e a imagem: o disco que as contém é a própria mídia.
        const string FindMediaDrives = """
            for %%f in ("%XML_FILE%") do set "MEDIA_XML=%%~df"
            for %%f in ("%IMAGE_FILE%") do set "MEDIA_IMAGE=%%~df"
            """;

        // Cada verificação é um findstr sobre o "detail disk": encontrar (&&) ou não (||) reprova o disco.
        IEnumerable<(string Match, string Operator, string Problem)> DiskChecks()
        {
            foreach (var media in new[] { "%MEDIA_XML:~0,1%", "%MEDIA_IMAGE:~0,1%" })
                yield return ($"/i /r /c:\"^  [^ ]*  *[0-9][0-9]*  *{media}  \"", "&&", "holds the installation media");
            if (disk.OnlyFixedDisk)
                yield return ("/i /c:\": USB\" /c:\": SD\" /c:\": MMC\"", "&&", "is removable");
            if (disk.OnlySataNvmeScsi)
                yield return ("/i /c:\": SATA\" /c:\": NVMe\" /c:\": SCSI\" /c:\": IDE\" /c:\": SAS\" /c:\": RAID\"", "||", "is unsupported");
        }

        if (!custom && !ask)
        {
            Block(FindMediaDrives);
            Embed(CheckScriptPath, BuildCheckDiskScript(target), escape: false);
            Line("call :print \"Inspecting target disk\"");
            Line($"diskpart.exe /s {CheckScriptPath} >{CheckOutputPath} || call :fail \"Could not inspect disk {target}.\"");
            foreach (var (match, op, problem) in DiskChecks())
                Line($"findstr.exe {match} {CheckOutputPath} >nul {op} call :fail \"Disk {target} {problem}.\"");
            if (disk.RequireEmptyDisk)
                Line($"findstr.exe /r /c:\"^  *---\" {CheckOutputPath} >nul && call :fail \"Disk {target} is not empty.\"");
        }

        Block("""
            wpeutil.exe UpdateBootInfo
            for /f "tokens=3" %%t in ('reg.exe query HKLM\System\CurrentControlSet\Control /v PEFirmwareType') do (
                if %%t == 0x1 (
                    set "LAYOUT=MBR"
                    set "FIRMWARE=BIOS"
                ) else if %%t == 0x2 (
                    set "LAYOUT=GPT"
                    set "FIRMWARE=UEFI"
                ) else (
                    call :fail "Unexpected PEFirmwareType value %%t."
                )
            )
            """);

        // Layout fixo que não combina com o firmware aborta antes de apagar qualquer coisa.
        if (!custom && disk.Layout != UnattendPartitionLayout.Automatic)
        {
            var expected = disk.Layout == UnattendPartitionLayout.Mbr ? "MBR" : "GPT";
            Line($"if not \"%LAYOUT%\" == \"{expected}\" call :fail \"The answer file expects a {expected} layout, but the computer booted in %FIRMWARE% mode.\"");
        }

        // A imagem é conferida antes do diskpart: um erro aqui deixa o disco intacto.
        var edition = UnattendCatalogs.Editions.FirstOrDefault(e => e.Id == general.Edition);
        var byName = edition is { GenericKey.Length: > 0 };
        if (byName)
        {
            // O nome no install.wim varia em ISOs localizadas ou modificadas: confirma antes de usar.
            Line($"set \"IMG_NAME=Windows %OS_VERSION% {edition!.Name}\"");
            Block("""
                set "IMG_PARAM=/Name:"%IMG_NAME%""
                dism.exe /Get-WimInfo /WimFile:"%IMAGE_FILE%" /Name:"%IMG_NAME%" >nul && goto :image_selected
                call :print "Image %IMG_NAME% not found, choose one of the images below"
                """);
        }

        Block("""
            dism.exe /Get-WimInfo /WimFile:"%IMAGE_FILE%" || call :fail "Could not read the Windows image."
            :choice
            set "CHOICE="
            set /p "CHOICE=Enter index of the image you want to install: " || goto :choice
            dism.exe /Get-WimInfo /WimFile:"%IMAGE_FILE%" /Index:%CHOICE% >nul || goto :choice
            set "IMG_PARAM=/Index:%CHOICE%"
            """);
        if (byName)
            Line(":image_selected");

        // A escolha do disco é a última pergunta: dali em diante a instalação segue sozinha.
        if (ask)
        {
            Block(FindMediaDrives);
            Embed(@"X:\list.txt", ["LIST DISK"], escape: false);
            Block($"""
                :select_disk
                call :print "Choose the disk where Windows will be installed"
                diskpart.exe /s X:\list.txt || call :fail "Could not list the disks."
                set "TARGET_DISK="
                set /p "TARGET_DISK=Disk number: " || goto :select_disk
                echo:%TARGET_DISK%| findstr.exe /r /x "[0-9][0-9]*" >nul || goto :select_disk
                """);
            Embed(CheckScriptPath, BuildCheckDiskScript(target), escape: false);
            Block($"""
                set "DISK_PROBLEM="
                diskpart.exe /s {CheckScriptPath} >{CheckOutputPath} || set "DISK_PROBLEM=could not be read"
                if defined DISK_PROBLEM goto :disk_rejected
                """);
            foreach (var (match, op, problem) in DiskChecks())
                Line($"findstr.exe {match} {CheckOutputPath} >nul {op} set \"DISK_PROBLEM={problem}\"");
            Block($"""
                if defined DISK_PROBLEM goto :disk_rejected
                type {CheckOutputPath}
                set "CONFIRM="
                set /p "CONFIRM=Everything on disk %TARGET_DISK% will be erased. Type ERASE to continue: " || goto :select_disk
                if /i not "%CONFIRM%" == "ERASE" goto :select_disk
                goto :disk_selected
                :disk_rejected
                call :print "Disk %TARGET_DISK% %DISK_PROBLEM%."
                goto :select_disk
                :disk_selected
                """);
        }

        void RunDiskpart(string path, string message)
        {
            Line($"call :print \"{message}\"");
            if (disk.PauseBeforePartitioning)
                Line("pause");
            Line($"diskpart.exe /s {path} || call :fail \"diskpart.exe encountered an error.\"");
        }

        if (custom)
        {
            Embed(DiskpartScriptPath, SplitLines(disk.CustomDiskpartScript), escape: true);
            RunDiskpart(DiskpartScriptPath, "diskpart will now execute your script");
        }
        else
        {
            var message = $"diskpart will now wipe, partition and format disk {target}";
            if (disk.Layout == UnattendPartitionLayout.Automatic)
            {
                Embed(@"X:\GPT.txt", BuildDiskpartScript(disk, UnattendPartitionLayout.Gpt, target), escape: false);
                Embed(@"X:\MBR.txt", BuildDiskpartScript(disk, UnattendPartitionLayout.Mbr, target), escape: false);
                RunDiskpart(@"X:\%LAYOUT%.txt", message);
            }
            else
            {
                Embed(DiskpartScriptPath, BuildDiskpartScript(disk, disk.Layout, target), escape: false);
                RunDiskpart(DiskpartScriptPath, message);
            }
        }

        var compact = disk.CompactOs ? " /Compact" : "";
        Line("call :print \"Applying Windows image to target disk\"");
        Line($"dism.exe /Apply-Image /ImageFile:%IMAGE_FILE% %SWM_PARAM% %IMG_PARAM% /ApplyDir:W:\\{compact} || call :fail \"dism.exe encountered an error.\"");
        Block("""
            call :print "Making system partition bootable"
            bcdboot.exe W:\Windows /s S: || call :fail "bcdboot.exe encountered an error."
            if %LAYOUT% == GPT (
                bcdedit.exe /set {fwbootmgr} bootsequence {bootmgr} || call :fail "bcdedit.exe encountered an error."
            )
            if defined MSU_FOLDER (
                call :print "Adding packages from %MSU_FOLDER% to new installation"
                dism.exe /Add-Package /Image:W:\ /PackagePath:%MSU_FOLDER% /ScratchDir:W:\Windows\Temp || call :fail "dism.exe encountered an error."
            )
            """);

        var keepsRecovery = custom
            ? RecoveryMarkers.Any(k => disk.CustomDiskpartScript.Contains(k, StringComparison.OrdinalIgnoreCase))
            : disk.Recovery == UnattendRecoveryMode.Partition;
        if (!keepsRecovery)
        {
            Line("call :print \"Deleting winre.wim file to avoid creation of recovery partition\"");
            Line(@"del W:\Windows\System32\Recovery\winre.wim");
        }

        Block("""
            call :print "Copying answer file to target disk"
            mkdir W:\Windows\Panther
            copy %XML_FILE% W:\Windows\Panther\unattend.xml
            if defined PEDRIVERS_FOLDER (
                call :print "Adding drivers from %PEDRIVERS_FOLDER% to new installation"
                dism.exe /Add-Driver /Image:W:\ /Driver:"%PEDRIVERS_FOLDER%" /Recurse
            )
            """);
        AppendExtraDrivers(Line, disk.DriverPaths, offlineImage: true);

        if (virtIo)
        {
            Block("""
                if defined VIRTIO_DRIVE (
                    call :print "Adding VirtIO drivers from %VIRTIO_DRIVE% to new installation"
                    dism.exe /Add-Driver /Image:W:\ /Driver:"%VIRTIO_DRIVE%\vioscsi\w%OS_VERSION%\%PROCESSOR_ARCHITECTURE%\vioscsi.inf"
                    dism.exe /Add-Driver /Image:W:\ /Driver:"%VIRTIO_DRIVE%\viostor\w%OS_VERSION%\%PROCESSOR_ARCHITECTURE%\viostor.inf"
                    dism.exe /Add-Driver /Image:W:\ /Driver:"%VIRTIO_DRIVE%\NetKVM\w%OS_VERSION%\%PROCESSOR_ARCHITECTURE%\netkvm.inf"
                )
                """);
        }

        if (general.TimeZone.Length > 0)
        {
            Line("call :print \"Setting time zone\"");
            Line($"dism.exe /Image:W:\\ /Set-TimeZone:\"{general.TimeZone}\"");
        }

        if (disk.Disable8Dot3Names)
        {
            Block("""
                call :print "Disabling 8.3 file names"
                fsutil.exe 8dot3name set W: 1
                fsutil.exe 8dot3name strip /s /f W:\
                reg.exe LOAD HKLM\mount W:\Windows\System32\config\SYSTEM
                reg.exe ADD HKLM\mount\ControlSet001\Control\FileSystem /v NtfsDisable8dot3NameCreation /t REG_DWORD /d 1 /f
                reg.exe UNLOAD HKLM\mount
                """);
        }

        if (disk.PagingFile != UnattendPagingFileMode.Automatic)
        {
            var data = disk.PagingFile == UnattendPagingFileMode.Custom
                ? Invariant($" /d \"C:\\pagefile.sys {disk.PagingInitialMb} {disk.PagingMaximumMb}\"")
                : "";
            Line("call :print \"Configuring paging file\"");
            Line(@"reg.exe LOAD HKLM\mount W:\Windows\System32\config\SYSTEM");
            Line($"reg.exe add \"HKLM\\mount\\ControlSet001\\Control\\Session Manager\\Memory Management\" /v PagingFiles /t REG_MULTI_SZ /f{data}");
            Line(@"reg.exe UNLOAD HKLM\mount");
        }

        Block("""
            set "ROBOCOPY_ARGS=/E /XX /COPY:DAT /DCOPY:DAT /R:0 /MT:16 /NFL /NDL /NJH /NJS /NP"
            if defined OEM_FOLDER (
                call :print "Copying contents of %OEM_FOLDER%"
                if exist "%OEM_FOLDER%\$$" robocopy.exe "%OEM_FOLDER%\$$" W:\Windows %ROBOCOPY_ARGS%
                if exist "%OEM_FOLDER%\$1" robocopy.exe "%OEM_FOLDER%\$1" W:\ %ROBOCOPY_ARGS%
                for %%d in (C D E F G H I J K L M N O P Q R S T U V W X Y Z) do (
                    if exist "%OEM_FOLDER%\%%d" robocopy.exe "%OEM_FOLDER%\%%d" %%d:\ %ROBOCOPY_ARGS%
                )
            )
            call :print "Computer will now reboot"
            """);
        if (disk.PauseBeforeReboot)
            Line("pause");
        Block("""
            wpeutil.exe reboot
            goto :eof
            :fail
            echo:
            echo:Fatal error: %~1
            echo:
            pause
            exit 1
            :print
            echo:
            echo:*** %~1 ***
            echo:
            goto :eof
            :find_image
            if defined IMAGE_FILE goto :eof
            if exist %1\sources\install.wim set "IMAGE_FILE=%1\sources\install.wim" & goto :eof
            if exist %1\sources\install.esd set "IMAGE_FILE=%1\sources\install.esd" & goto :eof
            if exist %1\sources\install.swm set "IMAGE_FILE=%1\sources\install.swm" & set "SWM_PARAM=/SWMFile:%1\sources\install*.swm"
            goto :eof
            """);

        return SplitLines(s.ToString());
    }

    /// <summary>
    /// Drivers extras configurados: <c>drvload</c> no PE em execução ou, com <paramref name="offlineImage"/>,
    /// <c>DISM /Add-Driver</c> na imagem já aplicada em <c>W:\</c>.
    /// </summary>
    private static void AppendExtraDrivers(Action<string> line, IReadOnlyList<string> driverPaths, bool offlineImage)
    {
        if (driverPaths.Count == 0)
            return;

        line(offlineImage
            ? "call :print \"Adding configured extra drivers to new installation\""
            : "call :print \"Loading configured extra drivers\"");
        foreach (var driverPath in driverPaths)
        {
            if (offlineImage)
            {
                line("set \"DRIVER_RECURSE=\"");
                line($"if exist \"{driverPath}\\*\" set \"DRIVER_RECURSE=/Recurse\"");
                line($"dism.exe /Add-Driver /Image:W:\\ /Driver:\"{driverPath}\" %DRIVER_RECURSE%");
            }
            else
            {
                line($"if exist \"{driverPath}\\*\" (");
                line($"    for /R \"{driverPath}\" %%f IN (*.inf) do drvload.exe \"%%f\"");
                line($") else drvload.exe \"{driverPath}\"");
            }
        }
    }

    /// <summary>Comando único que localiza e executa um script <c>pe.cmd</c> externo na raiz da ISO ou pendrive.</summary>
    public static string BuildExternalRunnerCommand(string fileName = "pe.cmd") =>
        $"cmd.exe /c \"for %d in (C D E F G H I J K L M N O P Q R S T U V W X Y Z) do @if exist %d:\\{fileName} call %d:\\{fileName}\"";

    /// <summary>Gera o conteúdo UTF-8 (sem BOM, CRLF) do script <c>pe.cmd</c> para gravação externa na ISO ou pendrive.</summary>
    public static byte[] BuildScriptBytes(UnattendPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var lines = plan.DiskAndPe.PeMode == UnattendPeMode.CustomScript
            ? SplitLines(plan.DiskAndPe.CustomPeScript)
            : Build(plan);
        var content = string.Join("\r\n", lines) + "\r\n";
        return new UTF8Encoding(false).GetBytes(content);
    }

    /// <summary>
    /// Comandos <c>echo</c> que recriam o script em <see cref="PeScriptPath"/>, cada um dentro do limite de
    /// <c>Path</c>, seguidos do comando que o executa.
    /// </summary>
    public static IReadOnlyList<string> ToRunCommands(IEnumerable<string> script)
    {
        const string prefix = $"cmd.exe /c >>{PeScriptPath} (";
        var commands = new List<string>();
        var current = new StringBuilder();

        void Flush()
        {
            if (current.Length > 0)
                commands.Add($"{prefix}{current})");
            current.Clear();
        }

        foreach (var segment in Echo(script, escape: true))
        {
            if (prefix.Length + segment.Length + 1 > MaxCommandLength)
                throw new UnattendException($"A line is too long for the Windows PE script, add line breaks: '{segment[..80]}…'");

            if (current.Length > 0 && prefix.Length + current.Length + 1 + segment.Length + 1 > MaxCommandLength)
                Flush();
            if (current.Length > 0)
                current.Append('&');
            current.Append(segment);
        }

        Flush();
        commands.Add($"cmd.exe /c \"{PeScriptPath}\"");
        return commands;
    }

    private static IEnumerable<string> Echo(IEnumerable<string> lines, bool escape)
    {
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0)
                continue;

            var sb = new StringBuilder("echo:");
            foreach (var c in line)
            {
                if (escape && c is '^' or '&' or '<' or '>' or '|' or '%' or ')' or '"')
                    sb.Append('^');
                sb.Append(c);
            }

            yield return sb.ToString();
        }
    }

    internal static List<string> SplitLines(string text) => [.. text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n')];

    private static string Invariant(FormattableString value) => value.ToString(CultureInfo.InvariantCulture);
}
