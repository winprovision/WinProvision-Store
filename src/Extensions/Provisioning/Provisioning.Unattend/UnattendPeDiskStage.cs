// Adaptado de unattend-generator (modifier/Disk.cs, CommandBuilder e EchoProcessor).
// Copyright (c) 2024-2026 Christoph Schneegans. MIT License.
using System.Globalization;

namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Etapa 3: confere ou pergunta o disco alvo e o particiona.</summary>
internal static class UnattendPeDiskStage
{
    private const string DiskpartScriptPath = @"X:\diskpart.txt";
    private const string CheckScriptPath = @"X:\check.txt";
/// <summary>Caminho completo: nenhum outro <c>find</c> do PATH entra no lugar.</summary>
    private const string Find = @"%SystemRoot%\System32\find.exe";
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

        // Verificações sobre o "detail disk" e a lista de partições; cada linha reprova o disco chamando "reject".
        // Só com find.exe e o próprio cmd: o Windows PE não tem findstr.
        IEnumerable<string> DiskChecks(Func<string, string> reject)
        {
            foreach (var media in new[] { "%MEDIA_XML:~0,1%", "%MEDIA_IMAGE:~0,1%" })
            {
                // Linha de volume: "Volume 2  E  ..." ou, com foco nele, "* Volume 2  E  ...".
                var holds = reject("holds the installation media");
                yield return $"for /f \"usebackq tokens=1-4\" %%a in (\"{CheckOutputPath}\") do if /i \"%%c\"==\"{media}\" {holds}";
                yield return $"for /f \"usebackq tokens=1-4\" %%a in (\"{CheckOutputPath}\") do if \"%%a\"==\"*\" if /i \"%%d\"==\"{media}\" {holds}";
            }

            if (disk.OnlyFixedDisk)
            {
                foreach (var bus in new[] { "USB", "SD", "MMC" })
                    yield return $"{Find} /i \": {bus}\" {CheckOutputPath} <nul >nul && {reject("is removable")}";
            }

            if (disk.OnlySataNvmeScsi)
            {
                yield return "set \"BUS_OK=\"";
                yield return $"for %%t in (SATA NVMe SCSI IDE SAS RAID) do {Find} /i \": %%t\" {CheckOutputPath} <nul >nul && set \"BUS_OK=1\"";
                yield return $"if not defined BUS_OK {reject("is unsupported")}";
            }
        }

        if (!custom && !ask)
        {
            s.Block(FindMediaDrives);
            s.Embed(CheckScriptPath, BuildCheckDiskScript(target), escape: false);
            s.Line("call :print \"Inspecting target disk\"");
            s.Line($"diskpart.exe /s {CheckScriptPath} >{CheckOutputPath} || call :fail \"Could not inspect disk {target}.\"");
            foreach (var line in DiskChecks(problem => $"call :fail \"Disk {target} {problem}.\""))
                s.Line(line);
            // Só um disco sem partições não traz nenhuma tabela (linhas "---").
            if (disk.RequireEmptyDisk)
                s.Line($"{Find} \"---\" {CheckOutputPath} <nul >nul && call :fail \"Disk {target} is not empty.\"");
        }

        // A escolha do disco é a última pergunta: dali em diante a instalação segue sozinha.
        if (ask)
        {
            s.Block(FindMediaDrives);
            s.Embed(@"X:\list.txt", ["LIST DISK"], escape: false);
            s.Block("""
                :select_disk
                call :print "Choose the disk where Windows will be installed"
                diskpart.exe /s X:\list.txt || call :fail "Could not list the disks."
                """);
            s.Ask("TARGET_DISK", "Disk number: ", ":select_disk");
            s.Embed(CheckScriptPath, BuildCheckDiskScript(target), escape: false);
            s.Block($"""
                set "DISK_PROBLEM="
                diskpart.exe /s {CheckScriptPath} >{CheckOutputPath} || set "DISK_PROBLEM=could not be read"
                if defined DISK_PROBLEM goto :disk_rejected
                """);
            foreach (var line in DiskChecks(problem => $"set \"DISK_PROBLEM={problem}\""))
                s.Line(line);
            s.Block($"""
                if defined DISK_PROBLEM goto :disk_rejected
                type {CheckOutputPath}
                """);
            s.Ask("CONFIRM", "Everything on disk %TARGET_DISK% will be erased. Type ERASE to continue: ", ":select_disk", "ERASE");
            s.Block("""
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
