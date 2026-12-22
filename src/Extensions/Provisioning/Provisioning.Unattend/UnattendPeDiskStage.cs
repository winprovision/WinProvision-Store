// Adaptado de unattend-generator (modifier/Disk.cs, CommandBuilder e EchoProcessor).
// Copyright (c) 2024-2026 Christoph Schneegans. MIT License.
using System.Globalization;

namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Etapa 3: confere ou pergunta o disco alvo e o particiona.</summary>
internal static class UnattendPeDiskStage
{
    private const string DiskpartScriptPath = @"X:\diskpart.txt";
    private const string CheckScriptPath = @"X:\check.txt";
    private const string CheckOutputPath = @"X:\check.out";

    private static List<string> BuildCheckDiskScript(string target) =>
    [
        $"SELECT DISK={target}",
        "DETAIL DISK",
        "LIST PARTITION",
    ];

    public static void Append(UnattendPeScript s, UnattendPlan plan)
    {
        var disk = plan.DiskAndPe;
        s.Step("Preparing the target disk");

        var custom = disk.CustomDiskpartScript.Trim().Length > 0;
        var ask = !custom && disk.AskTargetDisk;
        var target = ask ? "%TARGET_DISK%" : disk.DiskIndex.ToString(CultureInfo.InvariantCulture);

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
            s.Block(FindMediaDrives);
            s.Embed(CheckScriptPath, BuildCheckDiskScript(target), escape: false);
            s.Line("call :print \"Inspecting target disk\"");
            s.Line($"diskpart.exe /s {CheckScriptPath} >{CheckOutputPath} || call :fail \"Could not inspect disk {target}.\"");
            foreach (var (match, op, problem) in DiskChecks())
                s.Line($"findstr.exe {match} {CheckOutputPath} >nul {op} call :fail \"Disk {target} {problem}.\"");
            if (disk.RequireEmptyDisk)
                s.Line($"findstr.exe /r /c:\"^  *---\" {CheckOutputPath} >nul && call :fail \"Disk {target} is not empty.\"");
        }

        // A escolha do disco é a última pergunta: dali em diante a instalação segue sozinha.
        if (ask)
        {
            s.Block(FindMediaDrives);
            s.Embed(@"X:\list.txt", ["LIST DISK"], escape: false);
            s.Block($"""
                :select_disk
                call :print "Choose the disk where Windows will be installed"
                diskpart.exe /s X:\list.txt || call :fail "Could not list the disks."
                set "TARGET_DISK="
                set /p "TARGET_DISK=Disk number: " || goto :select_disk
                echo:%TARGET_DISK%| findstr.exe /r /x "[0-9][0-9]*" >nul || goto :select_disk
                """);
            s.Embed(CheckScriptPath, BuildCheckDiskScript(target), escape: false);
            s.Block($"""
                set "DISK_PROBLEM="
                diskpart.exe /s {CheckScriptPath} >{CheckOutputPath} || set "DISK_PROBLEM=could not be read"
                if defined DISK_PROBLEM goto :disk_rejected
                """);
            foreach (var (match, op, problem) in DiskChecks())
                s.Line($"findstr.exe {match} {CheckOutputPath} >nul {op} set \"DISK_PROBLEM={problem}\"");
            s.Block($"""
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
            s.Line($"call :print \"{message}\"");
            if (disk.PauseBeforePartitioning)
                s.Line("pause");
            s.Line($"diskpart.exe /s {path} || call :fail \"diskpart.exe encountered an error.\"");
        }

        if (custom)
        {
            s.Embed(DiskpartScriptPath, UnattendWinPeScriptBuilder.SplitLines(disk.CustomDiskpartScript), escape: true);
            RunDiskpart(DiskpartScriptPath, "diskpart will now execute your script");
        }
        else
        {
            var message = $"diskpart will now wipe, partition and format disk {target}";
            if (disk.Layout == UnattendPartitionLayout.Automatic)
            {
                s.Embed(@"X:\GPT.txt", UnattendWinPeScriptBuilder.BuildDiskpartScript(disk, UnattendPartitionLayout.Gpt, target), escape: false);
                s.Embed(@"X:\MBR.txt", UnattendWinPeScriptBuilder.BuildDiskpartScript(disk, UnattendPartitionLayout.Mbr, target), escape: false);
                RunDiskpart(@"X:\%LAYOUT%.txt", message);
            }
            else
            {
                s.Embed(DiskpartScriptPath, UnattendWinPeScriptBuilder.BuildDiskpartScript(disk, disk.Layout, target), escape: false);
                RunDiskpart(DiskpartScriptPath, message);
            }
        }
    }
}
