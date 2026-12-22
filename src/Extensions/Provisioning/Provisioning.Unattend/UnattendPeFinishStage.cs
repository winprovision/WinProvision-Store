// Adaptado de unattend-generator (modifier/Disk.cs, CommandBuilder e EchoProcessor).
// Copyright (c) 2024-2026 Christoph Schneegans. MIT License.
namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Etapa 6 e sub-rotinas: copia <c>$OEM$</c>, grava o log, reinicia; <c>:find_image</c> fica no fim.</summary>
internal static class UnattendPeFinishStage
{
    public static void Append(UnattendPeScript s, UnattendPlan plan)
    {
        var disk = plan.DiskAndPe;

        s.Step("Finishing");
        s.Block("""
            set "ROBOCOPY_ARGS=/E /XX /COPY:DAT /DCOPY:DAT /R:0 /MT:16 /NFL /NDL /NJH /NJS /NP"
            if defined OEM_FOLDER (
                call :print "Copying contents of %OEM_FOLDER%"
                if exist "%OEM_FOLDER%\$$" robocopy.exe "%OEM_FOLDER%\$$" W:\Windows %ROBOCOPY_ARGS% & if errorlevel 8 call :warn "Some OEM files were not copied."
                if exist "%OEM_FOLDER%\$1" robocopy.exe "%OEM_FOLDER%\$1" W:\ %ROBOCOPY_ARGS% & if errorlevel 8 call :warn "Some OEM files were not copied."
                for %%d in (C D E F G H I J K L M N O P Q R S T U V W X Y Z) do (
                    if exist "%OEM_FOLDER%\%%d" robocopy.exe "%OEM_FOLDER%\%%d" %%d:\ %ROBOCOPY_ARGS% & if errorlevel 8 call :warn "Some OEM files were not copied."
                )
            )
            if defined WARNINGS call :print "Finished with warnings, see Windows\Panther\winprovision-pe.log"
            call :print "Computer will now reboot"
            call :save_log
            """);
        if (disk.PauseBeforeReboot)
            s.Line("pause");
        s.Block("""
            wpeutil.exe reboot
            goto :eof
            :fail
            echo:
            echo:Fatal error: %~1
            echo:
            >>"%LOG%" echo:[%TIME%] FATAL: %~1
            call :save_log
            if defined MEDIA_XML copy /y "%LOG%" "%MEDIA_XML%\winprovision-pe.log" >nul 2>nul
            echo:Log: %LOG%
            echo:Press any key to open a command prompt for diagnosis.
            pause >nul
            cmd.exe /k
            exit 1
            :warn
            set "WARNINGS=1"
            call :print "WARNING: %~1"
            goto :eof
            :print
            echo:
            echo:*** %~1 ***
            echo:
            >>"%LOG%" echo:[%TIME%] %~1
            goto :eof
            :save_log
            if not defined TARGET_READY goto :eof
            copy /y "%LOG%" W:\Windows\Panther\winprovision-pe.log >nul 2>nul
            copy /y X:\Windows\Logs\DISM\dism.log W:\Windows\Panther\winprovision-dism.log >nul 2>nul
            goto :eof
            :find_image
            if defined IMAGE_FILE goto :eof
            if exist %1\sources\install.wim set "IMAGE_FILE=%1\sources\install.wim" & goto :eof
            if exist %1\sources\install.esd set "IMAGE_FILE=%1\sources\install.esd" & goto :eof
            if exist %1\sources\install.swm set "IMAGE_FILE=%1\sources\install.swm" & set "SWM_PARAM=/SWMFile:%1\sources\install*.swm"
            goto :eof
            """);
    }
}
