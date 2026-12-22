using System.Text;
using WinProvision.Providers.Provisioning.Unattend;
using Xunit;
using static WinProvision.Provisioning.Unattend.Tests.TestPlans;

namespace WinProvision.Provisioning.Unattend.Tests;

public sealed class WinPeTests
{
    private static IReadOnlyList<string> Diskpart(UnattendDiskSection disk, UnattendPartitionLayout layout) =>
        UnattendWinPeScriptBuilder.BuildDiskpartScript(disk, layout, "0");

    [Fact]
    public void GptOrderIsEfiMsrWindowsRecovery()
    {
        Assert.Equal(
        [
            "SELECT DISK=0", "CLEAN", "CONVERT GPT",
            "CREATE PARTITION EFI SIZE=300", "FORMAT QUICK FS=FAT32 LABEL=\"System\"", "ASSIGN LETTER=S",
            "CREATE PARTITION MSR SIZE=16",
            "CREATE PARTITION PRIMARY", "SHRINK MINIMUM=1000", "FORMAT QUICK FS=NTFS LABEL=\"Windows\"", "ASSIGN LETTER=W",
            "CREATE PARTITION PRIMARY", "FORMAT QUICK FS=NTFS LABEL=\"Recovery\"", "ASSIGN LETTER=R",
            "SET ID=\"de94bba4-06d1-4d40-a16a-bfd50179d6ac\"", "GPT ATTRIBUTES=0x8000000000000001",
        ], Diskpart(new(), UnattendPartitionLayout.Gpt));
    }

    [Fact]
    public void GptWithoutRecoveryStopsAtWindows()
    {
        var script = Diskpart(new() { Recovery = UnattendRecoveryMode.None }, UnattendPartitionLayout.Gpt);
        Assert.Equal("ASSIGN LETTER=W", script[^1]);
        Assert.DoesNotContain(script, l => l.StartsWith("SHRINK", StringComparison.Ordinal));
    }

    [Fact]
    public void MbrIsSystemReservedThenWindows()
    {
        var script = Diskpart(new() { Recovery = UnattendRecoveryMode.None }, UnattendPartitionLayout.Mbr);
        Assert.Equal(
        [
            "SELECT DISK=0", "CLEAN", "CREATE PARTITION PRIMARY SIZE=300", "FORMAT QUICK FS=NTFS LABEL=\"System\"",
            "ASSIGN LETTER=S", "ACTIVE", "CREATE PARTITION PRIMARY", "FORMAT QUICK FS=NTFS LABEL=\"Windows\"", "ASSIGN LETTER=W",
        ], script);
    }

    private static string Script(UnattendDiskSection disk) =>
        string.Join('\n', UnattendWinPeScriptBuilder.Build(new UnattendPlan { DiskAndPe = disk with { PeMode = UnattendPeMode.GeneratedScript } }));

    [Fact]
    public void SafetyFlagsControlTheTargetDiskQuery()
    {
        var safe = Script(new() { OnlyFixedDisk = true, OnlySataNvmeScsi = true });
        Assert.DoesNotContain("target.vbs", safe, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("cscript.exe", safe, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("diskpart.exe /s X:\\check.txt", safe);
        Assert.Contains("LIST PARTITION", safe);
        Assert.Contains("DETAIL DISK", safe);
        Assert.Contains(": USB", safe);
        Assert.Contains("SATA NVMe SCSI", safe);
        Assert.Contains("SELECT DISK=0", safe);

        var direct = Script(new() { RequireEmptyDisk = false, DiskIndex = 2 });
        // Sem filtro nenhum, o disco ainda é inspecionado para nunca apagar a própria mídia.
        Assert.Contains("holds the installation media", direct);
        Assert.DoesNotContain("is not empty", direct);
        Assert.Contains("SELECT DISK=2", direct);
    }

    [Fact]
    public void FirmwareMismatchAbortsBeforeDiskpart()
    {
        var script = Script(new());
        var guard = script.IndexOf("if not \"%LAYOUT%\" == \"GPT\" call :fail", StringComparison.Ordinal);
        Assert.InRange(guard, 0, script.IndexOf("diskpart.exe /s X:\\diskpart.txt", StringComparison.Ordinal));
    }

    [Fact]
    public void CompactModeAndRecovery()
    {
        Assert.Contains("/ApplyDir:W:\\ /Compact", Script(new() { CompactOs = true }));
        Assert.DoesNotContain("/Compact", Script(new()));
        Assert.Contains("del W:\\Windows\\System32\\Recovery\\winre.wim", Script(new() { Recovery = UnattendRecoveryMode.None }));
        Assert.DoesNotContain("winre.wim", Script(new()));
    }

    [Fact]
    public void ExtraDriversAreInjectedOnceAfterTheImageIsApplied()
    {
        string[] drivers = [@"D:\Drivers\IRST", @"D:\Drivers\net.inf"];
        var script = Script(new() { DriverPaths = drivers });
        var applied = script.IndexOf("/Apply-Image", StringComparison.Ordinal);
        foreach (var driver in drivers)
        {
            var command = $"/Add-Driver /Image:W:\\ /Driver:\"{driver}\"";
            Assert.Equal(2, script.Split(command).Length);
            Assert.True(script.IndexOf(command, StringComparison.Ordinal) > applied);
            Assert.True(script.IndexOf($"drvload.exe \"{driver}\"", StringComparison.Ordinal) < script.IndexOf("diskpart.exe /s", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void EditionNameFallsBackToAnInteractiveIndex()
    {
        var script = string.Join('\n', UnattendWinPeScriptBuilder.Build(Preset(UnattendPresets.VirtualMachine)));
        Assert.Contains("/Name:\"%IMG_NAME%\" >nul && goto :image_selected", script);
        Assert.Contains("set \"IMG_PARAM=/Index:%CHOICE%\"", script);
        Assert.True(script.IndexOf("\n:image_selected", StringComparison.Ordinal) < script.IndexOf("/Apply-Image", StringComparison.Ordinal));
    }

    [Fact]
    public void ScriptIsTheDefaultModeAndNativeModeWarnsAboutIgnoredDiskChecks()
    {
        Assert.Equal(UnattendPeMode.GeneratedScript, new UnattendPlan().DiskAndPe.PeMode);
        var native = UnattendValidator.Validate(new UnattendPlan { DiskAndPe = new() { PeMode = UnattendPeMode.Native } });
        Assert.Contains(native.Warnings, w => w.Code == "disk.safetyIgnored");
    }

    [Theory]
    [InlineData("pro")]
    [InlineData(UnattendCatalogs.InteractiveEdition)]
    public void ImageIsCheckedBeforeTheDiskIsTouched(string edition)
    {
        var script = string.Join('\n', UnattendWinPeScriptBuilder.Build(new UnattendPlan { General = new() { Edition = edition } }));
        var wipe = script.IndexOf(@"diskpart.exe /s X:\diskpart.txt", StringComparison.Ordinal);

        Assert.InRange(script.IndexOf("/Get-WimInfo", StringComparison.Ordinal), 0, wipe);
        Assert.InRange(script.IndexOf("/Index:%CHOICE% >nul || goto :choice", StringComparison.Ordinal), 0, wipe);
    }

    /// <summary>Executa a busca da imagem no cmd.exe, com pastas no lugar das unidades C: a Z:.</summary>
    [Theory]
    [InlineData("E", "D/install.swm E/install.wim", "E/install.wim", false)]
    [InlineData("D", "D/install.swm E/install.wim", "D/install.swm", true)]
    [InlineData("D", "D/install.wim E/install.esd", "D/install.wim", false)]
    [InlineData("E", "D/install.wim E/install.esd", "E/install.esd", false)]
    [InlineData("Z", "D/install.esd E/install.wim", "D/install.esd", false)]
    public void ImageSearchPrefersTheAnswerFileDriveAndStopsAtTheFirst(string media, string images, string expected, bool split)
    {
        var script = UnattendWinPeScriptBuilder.Build(new UnattendPlan()).ToList();
        var search = script.Where(l => l.Contains("call :find_image", StringComparison.Ordinal))
            .Select(l => l.Replace("%%~df", "%%~dpf", StringComparison.Ordinal).Replace("%%d:", "%~dp0%%d", StringComparison.Ordinal));
        var routine = script.SkipWhile(l => l != ":find_image").ToList();
        var folder = Directory.CreateTempSubdirectory("unattendimg");
        try
        {
            Assert.DoesNotContain(' ', folder.FullName);
            foreach (var image in images.Split(' '))
            {
                var parts = image.Split('/');
                var sources = Directory.CreateDirectory(Path.Combine(folder.FullName, parts[0], "sources"));
                File.WriteAllText(Path.Combine(sources.FullName, parts[1]), "");
            }

            string[] batch =
            [
                "@echo off", $"set \"XML_FILE=%~dp0{media}\\autounattend.xml\"", .. search,
                "echo %IMAGE_FILE%", "echo [%SWM_PARAM%]", "goto :eof", .. routine,
            ];
            var runner = Path.Combine(folder.FullName, "run.cmd");
            File.WriteAllText(runner, string.Join("\r\n", batch), Encoding.ASCII);
            var output = XmlBuilderTests.Run("cmd.exe", ["/d", "/c", runner]).Trim().Split('\n', StringSplitOptions.TrimEntries);

            var parts2 = expected.Split('/');
            Assert.EndsWith($@"{parts2[0]}\sources\{parts2[1]}", output[0].Replace(@"\\", @"\", StringComparison.Ordinal));
            if (split)
                Assert.EndsWith($@"{parts2[0]}\sources\install*.swm]", output[1].Replace(@"\\", @"\", StringComparison.Ordinal));
            else
                Assert.Equal("[]", output[1]);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(UnattendPeMode.Interactive, true, false, "Windows Setup asks where to install.")]
    [InlineData(UnattendPeMode.Native, true, false, "Windows Setup erases disk 0 without asking (GPT).")]
    [InlineData(UnattendPeMode.GeneratedScript, true, false, "The script installs on disk 0 only if it is empty (GPT).")]
    [InlineData(UnattendPeMode.GeneratedScript, false, false, "The script erases disk 0 without asking (GPT).")]
    [InlineData(UnattendPeMode.GeneratedScript, true, true, "The script asks which disk to use and erases it only after you type ERASE (GPT).")]
    public void SummaryTellsWhatWillBeErased(UnattendPeMode mode, bool onlyEmpty, bool ask, string expected)
    {
        var plan = new UnattendPlan { DiskAndPe = new() { PeMode = mode, RequireEmptyDisk = onlyEmpty, AskTargetDisk = ask } };

        Assert.Equal(expected, UnattendPlanSummary.Describe(plan)[1].ToString());
    }

    [Fact]
    public void StagesAreNumberedInOrder()
    {
        var script = Script(new());

        var positions = Enumerable.Range(1, 6).Select(n => script.IndexOf($"call :print \"[{n}/6] ", StringComparison.Ordinal)).ToList();
        Assert.DoesNotContain(-1, positions);
        Assert.Equal(positions.Order(), positions);
    }

    /// <summary>Roda as sub-rotinas de mensagem no cmd.exe: avisos e erro fatal ficam no log, também na mídia.</summary>
    [Fact]
    public void WarningsAndFatalErrorsReachTheLog()
    {
        var routines = UnattendWinPeScriptBuilder.Build(new UnattendPlan()).SkipWhile(l => l != ":fail").TakeWhile(l => l != ":find_image");
        var folder = Directory.CreateTempSubdirectory("unattendlog");
        try
        {
            var media = Directory.CreateDirectory(Path.Combine(folder.FullName, "media"));
            string[] batch =
            [
                "@echo off", "set \"LOG=%~dp0pe.log\"", "set \"MEDIA_XML=%~dp0media\"",
                "call :warn \"Could not set the time zone.\"", "if not defined WARNINGS echo NO-WARNINGS", "call :fail \"Boom.\"",
                .. routines.Select(l => l.Replace("cmd.exe /k", "rem", StringComparison.Ordinal).Replace("pause >nul", "rem", StringComparison.Ordinal)),
            ];
            var runner = Path.Combine(folder.FullName, "run.cmd");
            File.WriteAllText(runner, string.Join("\r\n", batch), Encoding.ASCII);
            var output = XmlBuilderTests.Run("cmd.exe", ["/d", "/c", runner]);

            var log = File.ReadAllText(Path.Combine(media.FullName, "winprovision-pe.log"));
            Assert.Contains("WARNING: Could not set the time zone.", log, StringComparison.Ordinal);
            Assert.Contains("FATAL: Boom.", log, StringComparison.Ordinal);
            Assert.Contains("Fatal error: Boom.", output, StringComparison.Ordinal);
            Assert.DoesNotContain("NO-WARNINGS", output, StringComparison.Ordinal);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static string DetailDisk(string letter, string type) => $"""
        Microsoft DiskPart version 10.0

        Copyright (C) Microsoft Corporation.
        On computer: MININT

        Disk 1 is now the selected disk.

        SAMSUNG SSD ({letter})
        Disk ID: 1234
        Type   : {type}

          Volume ###  Ltr  Label        Fs     Type        Size     Status     Info
          ----------  ---  -----------  -----  ----------  -------  ---------  --------
          Volume 2     {letter}   DATA         NTFS   Partition    476 GB  Healthy
        """;

    /// <summary>Roda o trecho de escolha do disco no cmd.exe, com o diskpart trocado por um arquivo pronto por disco.</summary>
    [Fact]
    public void AskedDiskSkipsTheMediaDiskAndNeedsConfirmation()
    {
        var plan = new UnattendPlan { DiskAndPe = new() { AskTargetDisk = true, OnlyFixedDisk = true } };
        var script = UnattendWinPeScriptBuilder.Build(plan).ToList();
        var start = script.FindIndex(l => l.StartsWith("for %%f in (\"%XML_FILE%\") do set", StringComparison.Ordinal));
        var end = script.IndexOf(":disk_selected");
        var folder = Directory.CreateTempSubdirectory("unattenddisk");
        try
        {
            // Disco 0 é o pendrive (letra E), 1 é removível, 2 é o alvo; 7 não existe.
            File.WriteAllText(Path.Combine(folder.FullName, "disk0.txt"), DetailDisk("E", "SATA"));
            File.WriteAllText(Path.Combine(folder.FullName, "disk1.txt"), DetailDisk("F", "USB"));
            File.WriteAllText(Path.Combine(folder.FullName, "disk2.txt"), DetailDisk("C", "NVMe"));
            File.WriteAllText(Path.Combine(folder.FullName, "answers.txt"), "abc\r\n\"\r\na&b\r\n   \r\n7\r\n0\r\n1\r\n2\r\n\"&echo HACK\r\n2\r\nerase\r\n");
            File.WriteAllText(Path.Combine(folder.FullName, "disks.txt"),
                "  Disk ###  Status\r\n  --------  ------\r\n  Disk 0    Online\r\n  Disk 1    Online\r\n  Disk 2    Online\r\n");
            File.WriteAllText(Path.Combine(folder.FullName, "diskpart.cmd"), string.Join("\r\n",
                "@echo off",
                "if /i \"%~nx1\"==\"list.txt\" type \"%~dp0disks.txt\" & exit /b 0",
                "for /f \"tokens=2 delims==\" %%n in ('findstr SELECT %1') do (",
                "    if not exist \"%~dp0disk%%n.txt\" exit /b 1",
                "    type \"%~dp0disk%%n.txt\"",
                ")"));

            var body = script.GetRange(start, end - start + 1)
                .Select(l => l.Replace(@"X:\", @"%~dp0", StringComparison.Ordinal)
                    .Replace("diskpart.exe /s ", @"call ""%~dp0diskpart.cmd"" ", StringComparison.Ordinal));
            string[] batch =
            [
                "@echo off", "set \"XML_FILE=E:\\autounattend.xml\"", "set \"IMAGE_FILE=E:\\sources\\install.wim\"",
                .. body, "echo SELECTED=%TARGET_DISK%", "goto :eof", ":print", "echo %~1", "goto :eof",
            ];
            var runner = Path.Combine(folder.FullName, "run.cmd");
            File.WriteAllText(runner, string.Join("\r\n", batch), Encoding.ASCII);
            var output = XmlBuilderTests.Run("cmd.exe", ["/d", "/c", $"{runner} < {Path.Combine(folder.FullName, "answers.txt")}"]);

            // A lista já mostra modelo, tipo, volumes e o motivo da recusa de cada disco.
            Assert.Contains("Disk 2\r\n    SAMSUNG SSD (C)\r\n    Type   : NVMe\r\n", output, StringComparison.Ordinal);
            Assert.Contains("NOT AVAILABLE: holds the installation media", output, StringComparison.Ordinal);
            Assert.Contains("NOT AVAILABLE: is removable", output, StringComparison.Ordinal);
            Assert.Contains("Volume 2     C   DATA", output, StringComparison.Ordinal);
            Assert.Contains("Disk 7 could not be read.", output, StringComparison.Ordinal);
            Assert.Contains("Disk 0 holds the installation media.", output, StringComparison.Ordinal);
            Assert.Contains("Disk 1 is removable.", output, StringComparison.Ordinal);
            Assert.Contains("SELECTED=2", output, StringComparison.Ordinal);
            // A lista só volta após a confirmação errada; recusar um disco repete apenas a pergunta, sem esconder o motivo.
            Assert.Equal(2, output.Split("Choose the disk where").Length - 1);
            Assert.DoesNotContain("\nHACK", output, StringComparison.Ordinal);
            Assert.Equal(2, output.Split("Type ERASE to continue").Length - 1);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void AskedDiskCanBeCancelledBeforeAnyChange()
    {
        var script = UnattendWinPeScriptBuilder.Build(new UnattendPlan { DiskAndPe = new() { AskTargetDisk = true } }).ToList();
        var cancel = script.IndexOf(":cancel_install");

        Assert.Contains("if /i \"%TARGET_DISK%\"==\"Q\" goto :cancel_install", script);
        Assert.Equal(["wpeutil.exe reboot", "exit /b 0", ":disk_selected"], script.GetRange(cancel + 2, 3));
    }

    /// <summary>Roda as proteções do modo de disco fixo no cmd.exe sobre saídas de "detail disk" prontas.</summary>
    [Theory]
    [InlineData("", "NVMe", "PASSED")]
    [InlineData("  Partition ###  Type\r\n  -------------  ----", "NVMe", "Disk 0 is not empty.")]
    [InlineData("  Volume 2     E   DATA   NTFS", "NVMe", "Disk 0 holds the installation media.")]
    [InlineData("* Volume 2     E          NTFS", "NVMe", "Disk 0 holds the installation media.")]
    [InlineData("", "USB", "Disk 0 is removable.")]
    [InlineData("", "1394", "Disk 0 is unsupported.")]
    public void FixedDiskChecksStopBeforeErasing(string extra, string type, string expected)
    {
        var plan = new UnattendPlan { DiskAndPe = new() { OnlyFixedDisk = true, OnlySataNvmeScsi = true } };
        var script = UnattendWinPeScriptBuilder.Build(plan).ToList();
        var start = script.FindIndex(l => l.StartsWith("call :print \"Inspecting target disk", StringComparison.Ordinal)) + 2;
        var end = script.FindIndex(l => l.StartsWith("call :print \"diskpart will now", StringComparison.Ordinal));
        var folder = Directory.CreateTempSubdirectory("unattendfixed");
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "check.out"), $"SSD\r\nType   : {type}\r\n{extra}\r\n");
            string[] batch =
            [
                "@echo off", "set \"MEDIA_XML=E:\"", "set \"MEDIA_IMAGE=E:\"",
                .. script.GetRange(start, end - start).Select(l => l.Replace(@"X:\", @"%~dp0", StringComparison.Ordinal)),
                "echo PASSED", "goto :eof", ":fail", "echo %~1", "exit 1",
            ];
            var runner = Path.Combine(folder.FullName, "run.cmd");
            File.WriteAllText(runner, string.Join("\r\n", batch), Encoding.ASCII);

            Assert.Equal(expected, XmlBuilderTests.Run("cmd.exe", ["/d", "/c", runner]).Trim());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void PeScriptOnlyUsesToolsThatExistInWindowsPe()
    {
        var plan = new UnattendPlan { DiskAndPe = new() { AskTargetDisk = true, OnlyFixedDisk = true, OnlySataNvmeScsi = true } };

        foreach (var candidate in new[] { plan, new UnattendPlan() })
            Assert.DoesNotContain("findstr", string.Join('\n', UnattendWinPeScriptBuilder.Build(candidate)), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AskedDiskIsUsedByDiskpartAndRejectsOwnDiskpartScript()
    {
        var plan = new UnattendPlan { DiskAndPe = new() { AskTargetDisk = true } };
        var script = string.Join('\n', UnattendWinPeScriptBuilder.Build(plan));

        Assert.Contains("echo:SELECT DISK=%TARGET_DISK%", script, StringComparison.Ordinal);
        Assert.DoesNotContain("SELECT DISK=0", script, StringComparison.Ordinal);
        Assert.DoesNotContain("is not empty", script, StringComparison.Ordinal);
        Assert.True(script.IndexOf(":disk_selected", StringComparison.Ordinal) < script.IndexOf("diskpart.exe /s X:\\diskpart.txt", StringComparison.Ordinal));
        Assert.True(UnattendValidator.Validate(plan).IsValid);

        var custom = plan with { DiskAndPe = plan.DiskAndPe with { CustomDiskpartScript = "SELECT DISK=0\nASSIGN LETTER=W\nASSIGN LETTER=S" } };
        Assert.Contains(UnattendValidator.Validate(custom).Errors, e => e.Code == "disk.askCustom");
    }

    [Theory]
    [InlineData(UnattendPartitionLayout.Gpt, UnattendRecoveryMode.Partition, "4", new[] { "1", "2", "4" })]
    [InlineData(UnattendPartitionLayout.Gpt, UnattendRecoveryMode.None, "3", new[] { "1", "3" })]
    [InlineData(UnattendPartitionLayout.Mbr, UnattendRecoveryMode.Partition, "3", new[] { "1", "2", "3" })]
    [InlineData(UnattendPartitionLayout.Mbr, UnattendRecoveryMode.None, "2", new[] { "1", "2" })]
    public void NativeModeBuildsOfficialDiskConfigurationAndImageInstall(
        UnattendPartitionLayout layout,
        UnattendRecoveryMode recovery,
        string windowsPartitionId,
        string[] modifiedPartitionIds)
    {
        var plan = new UnattendPlan
        {
            DiskAndPe = new()
            {
                PeMode = UnattendPeMode.Native,
                Layout = layout,
                Recovery = recovery,
                DiskIndex = 1,
                CompactOs = true,
                DriverPaths = [@"D:\Drivers\IRST", @"D:\Drivers\VirtIO"],
            },
        };

        var doc = Build(plan);
        var xml = doc.ToString();
        Assert.DoesNotContain("pe.cmd", xml, StringComparison.OrdinalIgnoreCase);

        var winPe = Settings(doc, "windowsPE")!;
        var intl = winPe.Elements(U + "component").Single(c => (string?)c.Attribute("name") == "Microsoft-Windows-International-Core-WinPE");
        Assert.Equal("pt-BR", intl.Element(U + "SetupUILanguage")?.Element(U + "UILanguage")?.Value);
        Assert.Equal("pt-BR", intl.Element(U + "UILanguage")?.Value);

        var pnp = winPe.Elements(U + "component").Single(c => (string?)c.Attribute("name") == "Microsoft-Windows-PnpCustomizationsWinPE");
        Assert.Equal([@"D:\Drivers\IRST", @"D:\Drivers\VirtIO"], pnp.Descendants(U + "Path").Select(p => p.Value).ToArray());

        var disk = winPe.Descendants(U + "DiskConfiguration").Single().Element(U + "Disk")!;
        Assert.Equal("1", disk.Element(U + "DiskID")?.Value);
        Assert.Equal("true", disk.Element(U + "WillWipeDisk")?.Value);

        var modify = disk.Element(U + "ModifyPartitions")!.Elements(U + "ModifyPartition").ToList();
        Assert.Equal(Enumerable.Range(1, modify.Count).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)), modify.Select(m => m.Element(U + "Order")!.Value));
        Assert.Equal(modifiedPartitionIds, modify.Select(m => m.Element(U + "PartitionID")!.Value).ToArray());

        var osImage = winPe.Descendants(U + "ImageInstall").Single().Element(U + "OSImage")!;
        Assert.Equal("1", osImage.Element(U + "InstallTo")?.Element(U + "DiskID")?.Value);
        Assert.Equal(windowsPartitionId, osImage.Element(U + "InstallTo")?.Element(U + "PartitionID")?.Value);
        Assert.Equal("true", osImage.Element(U + "Compact")?.Value);
    }

    [Theory]
    [InlineData(UnattendPeMode.Native)]
    [InlineData(UnattendPeMode.GeneratedScript)]
    [InlineData(UnattendPeMode.CustomScript)]
    public void CompleteLabConfigRunsFirstInEveryPeMode(UnattendPeMode mode)
    {
        var plan = new UnattendPlan
        {
            General = new() { BypassWindows11Requirements = true },
            DiskAndPe = new() { PeMode = mode, CustomPeScript = "echo ok" },
        };
        var paths = Settings(Build(plan), "windowsPE")!.Descendants(U + "RunSynchronousCommand")
            .Select(c => c.Element(U + "Path")!.Value)
            .ToList();

        Assert.All(paths, p => Assert.True(p.Length <= 259, p));
        var labConfig = string.Concat(paths.Take(2));
        foreach (var check in new[] { "TPM", "SecureBoot", "RAM", "CPU", "Storage" })
            Assert.Contains($"/v Bypass{check}Check ", labConfig);
        Assert.DoesNotContain(paths.Skip(2), p => p.Contains("LabConfig", StringComparison.Ordinal));
    }

    [Fact]
    public void ExternalRunnerCommandFitsRunSynchronousLimit()
    {
        var command = UnattendWinPeScriptBuilder.BuildExternalRunnerCommand();
        Assert.True(command.Length <= UnattendWinPeScriptBuilder.MaxCommandLength, command);
        Assert.Contains(@"call %d:\pe.cmd", command);
    }

    [Fact]
    public void DismAndRobocopyUseFastFlagsAndVmIsoEmbedsSingleCommand()
    {
        var vm = Preset(UnattendPresets.VirtualMachine);
        var script = string.Join('\n', UnattendWinPeScriptBuilder.Build(vm));
        Assert.Contains("dism.exe /Apply-Image", script);
        Assert.DoesNotContain("/CheckIntegrity", script);
        Assert.DoesNotContain("/Verify", script);
        Assert.Contains("/MT:16 /NFL /NDL /NJH /NJS /NP", script);

        var image = UnattendIsoWriter.Build(vm);
        var primary = image.AsSpan(16 * 2048);
        var directory = image.AsSpan(System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(primary[158..]) * 2048);
        var first = directory[(directory[0] + directory[directory[0]])..];
        var xmlBytes = image.AsSpan(
            System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(first[2..]) * 2048,
            System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(first[10..]));
        var xmlDoc = UnattendXmlBuilder.ParseXml(Encoding.UTF8.GetString(xmlBytes));
        var winPeCommands = Settings(xmlDoc, "windowsPE")!.Descendants(U + "RunSynchronousCommand").ToList();
        Assert.Equal(3, winPeCommands.Count);
        Assert.Contains(@"call %d:\pe.cmd", winPeCommands[^1].Element(U + "Path")!.Value);

        var second = first[first[0]..];
        Assert.Equal("PE.CMD;1", Encoding.ASCII.GetString(second.Slice(33, second[32])));
    }

    /// <summary>Executa os <c>echo</c> no cmd.exe (em uma pasta temporária) e compara com o script original.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EchoCommandsRecreateTheScript(bool everything)
    {
        var plan = everything ? Everything() : Preset(UnattendPresets.VirtualMachine);
        var script = UnattendWinPeScriptBuilder.Build(plan);
        var commands = UnattendWinPeScriptBuilder.ToRunCommands(script);
        Assert.All(commands, c => Assert.True(c.Length <= UnattendWinPeScriptBuilder.MaxCommandLength, c));

        var folder = Directory.CreateTempSubdirectory("unattendpe");
        try
        {
            var target = Path.Combine(folder.FullName, "pe.cmd");
            Assert.DoesNotContain(' ', target);
            var batch = new StringBuilder("@echo off\r\n");
            foreach (var command in commands.SkipLast(1))
            {
                // Dentro de um .cmd o "%" precisaria ser dobrado; o Setup executa a linha diretamente.
                batch.Append(command["cmd.exe /c ".Length..].Replace(UnattendWinPeScriptBuilder.PeScriptPath, target).Replace("^%", "^%%")).Append("\r\n");
            }

            var runner = Path.Combine(folder.FullName, "run.cmd");
            File.WriteAllText(runner, batch.ToString(), Encoding.ASCII);
            XmlBuilderTests.Run("cmd.exe", ["/d", "/c", runner]);

            var expected = script.Select(l => l.Trim()).Where(l => l.Length > 0);
            Assert.Equal(expected, File.ReadAllLines(target));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
