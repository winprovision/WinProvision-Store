// Adaptado de unattend-generator (modifier/Disk.cs, CommandBuilder e EchoProcessor).
// Copyright (c) 2024-2026 Christoph Schneegans. MIT License.
namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Etapas 1 e 2: acha a mídia, carrega drivers, confere firmware e imagem. Nada é gravado em disco.</summary>
internal static class UnattendPeMediaStage
{
    public static void Append(UnattendPeScript s, UnattendPlan plan)
    {
        var general = plan.General;
        var disk = plan.DiskAndPe;
        var virtIo = plan.AccountsAndNetwork.VirtIoGuestTools;
        var custom = disk.CustomDiskpartScript.Trim().Length > 0;

        s.Line("@echo off");
        s.Line("set \"LOG=X:\\winprovision-pe.log\"");
        s.Step("Preparing installation media and drivers");
        // As proteções de disco dependem dele: sem a ferramenta, parar é melhor do que apagar sem conferir.
        s.Line("if not exist %SystemRoot%\\System32\\find.exe call :fail \"find.exe is missing from this Windows PE.\"");
        if (general.DisplayLanguage.Length > 0 && general.Keyboards.Count > 0)
        {
            s.Line("call :print \"Setting keyboard layout for PE session\"");
            s.Line($"wpeutil.exe SetKeyboardLayout {general.Keyboards[0]}");
        }

        s.Block("""
            for %%d in (C D E F G H I J K L M N O P Q T U V X Y Z) do (
                if exist %%d:\autounattend.xml set "XML_FILE=%%d:\autounattend.xml"
                if exist %%d:\$OEM$ set "OEM_FOLDER=%%d:\$OEM$"
                if exist %%d:\$WinPEDriver$ set "PEDRIVERS_FOLDER=%%d:\$WinPEDriver$"
                if exist %%d:\$WinPEPackage$ set "MSU_FOLDER=%%d:\$WinPEPackage$"
            """);
        if (virtIo)
            s.Line("    if exist %%d:\\virtio-win-guest-tools.exe set \"VIRTIO_DRIVE=%%d:\"");
        s.Block("""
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
            s.Block("""
                if defined VIRTIO_DRIVE (
                    call :print "Loading VirtIO drivers from %VIRTIO_DRIVE%"
                    drvload.exe "%VIRTIO_DRIVE%\vioscsi\w%OS_VERSION%\%PROCESSOR_ARCHITECTURE%\vioscsi.inf"
                    drvload.exe "%VIRTIO_DRIVE%\viostor\w%OS_VERSION%\%PROCESSOR_ARCHITECTURE%\viostor.inf"
                    drvload.exe "%VIRTIO_DRIVE%\NetKVM\w%OS_VERSION%\%PROCESSOR_ARCHITECTURE%\netkvm.inf"
                )
                """);
        }

        UnattendPeDrivers.Append(s, plan.DiskAndPe.DriverPaths, offlineImage: false);

        s.Step("Checking firmware and Windows image");
        s.Block("""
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
            s.Line($"if not \"%LAYOUT%\" == \"{expected}\" call :fail \"The answer file expects a {expected} layout, but the computer booted in %FIRMWARE% mode.\"");
        }

        // A imagem é conferida antes do diskpart: um erro aqui deixa o disco intacto.
        var edition = UnattendCatalogs.Editions.FirstOrDefault(e => e.Id == general.Edition);
        var byName = edition is { GenericKey.Length: > 0 };
        if (byName)
        {
            // O nome no install.wim varia em ISOs localizadas ou modificadas: confirma antes de usar.
            s.Line($"set \"IMG_NAME=Windows %OS_VERSION% {edition!.Name}\"");
            s.Block("""
                set "IMG_PARAM=/Name:"%IMG_NAME%""
                dism.exe /Get-WimInfo /WimFile:"%IMAGE_FILE%" /Name:"%IMG_NAME%" >nul && goto :image_selected
                call :print "Image %IMG_NAME% not found, choose one of the images below"
                """);
        }

        s.Block("""
            dism.exe /Get-WimInfo /WimFile:"%IMAGE_FILE%" || call :fail "Could not read the Windows image."
            :choice
            """);
        s.Ask("CHOICE", "Enter index of the image you want to install: ", ":choice");
        s.Block("""
            dism.exe /Get-WimInfo /WimFile:"%IMAGE_FILE%" /Index:%CHOICE% >nul || goto :choice
            set "IMG_PARAM=/Index:%CHOICE%"
            """);
        if (byName)
            s.Line(":image_selected");
    }
}
