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
            s.Line("goto :select_disk");

            // Confere o disco %TARGET_DISK%; o motivo da recusa, se houver, fica em DISK_PROBLEM.
            s.Line(":inspect_disk");
            s.Embed(CheckScriptPath, BuildCheckDiskScript(target), escape: false);
            s.Block($"""
                set "DISK_PROBLEM="
                diskpart.exe /s {CheckScriptPath} >{CheckOutputPath} || set "DISK_PROBLEM=could not be read"
                if defined DISK_PROBLEM goto :eof
                """);
            foreach (var line in DiskChecks(problem => $"set \"DISK_PROBLEM={problem}\""))
                s.Line(line);
            s.Line("goto :eof");

            // Modelo, tipo e volumes. As linhas do diskpart são traduzidas, então vale a posição: depois do
            // cabeçalho e do "disco selecionado" vêm o modelo (5ª linha), a identificação e o tipo (7ª).
            // As condições vão da última para a primeira para cada linha avançar um passo só.
            s.Block($"""
                :show_disk
                set "TARGET_DISK=%1"
                call :inspect_disk
                echo:
                echo:Disk %TARGET_DISK%
                for %%i in (1 2 3 4 5 6 7) do set "N%%i="
                for /f "usebackq delims=" %%a in ("{CheckOutputPath}") do (
                    if defined N6 if not defined N7 (echo:    %%a& set "N7=1")
                    if defined N5 if not defined N6 set "N6=1"
                    if defined N4 if not defined N5 (echo:    %%a& set "N5=1")
                    if defined N3 if not defined N4 set "N4=1"
                    if defined N2 if not defined N3 set "N3=1"
                    if defined N1 if not defined N2 set "N2=1"
                    if not defined N1 set "N1=1"
                )
                type {CheckOutputPath} | {Find} " Volume "
                if defined DISK_PROBLEM echo:    NOT AVAILABLE: %DISK_PROBLEM%
                goto :eof
                :select_disk
                call :print "Choose the disk where Windows will be installed"
                diskpart.exe /s X:\list.txt >X:\list.out || call :fail "Could not list the disks."
                type X:\list.out
                for /f "usebackq tokens=2" %%n in ("X:\list.out") do for /l %%i in (0,1,99) do if "%%n"=="%%i" call :show_disk %%i
                echo:
                echo:Type Q to cancel and restart without changing any disk.
                :ask_disk
                """);
            s.Ask("TARGET_DISK", "Disk number: ", ":ask_disk", "Q", orNumber: true);
            s.Block("""
                if /i "%TARGET_DISK%"=="Q" goto :cancel_install
                call :inspect_disk
                if defined DISK_PROBLEM goto :disk_rejected
                """);
            s.Line($"type {CheckOutputPath}");
            s.Ask("CONFIRM", "Everything on disk %TARGET_DISK% will be erased. Type ERASE to continue: ", ":select_disk", "ERASE");
            s.Block("""
                goto :disk_selected
                :disk_rejected
                call :print "Disk %TARGET_DISK% %DISK_PROBLEM%."
                goto :ask_disk
                :cancel_install
                call :print "Installation cancelled, no disk was changed."
                wpeutil.exe reboot
                exit /b 0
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
