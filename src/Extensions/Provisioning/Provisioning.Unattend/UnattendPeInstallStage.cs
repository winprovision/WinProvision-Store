// Adaptado de unattend-generator (modifier/Disk.cs, CommandBuilder e EchoProcessor).
// Copyright (c) 2024-2026 Christoph Schneegans. MIT License.
using System.Globalization;

namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Etapas 4 e 5: aplica a imagem, torna o disco inicializável e ajusta a instalação offline.</summary>
internal static class UnattendPeInstallStage
{
    private static readonly string[] RecoveryMarkers = ["SET ID=27", "LABEL=\"Recovery\"", "de94bba4-06d1-4d40-a16a-bfd50179d6ac"];

    public static void Append(UnattendPeScript s, UnattendPlan plan)
    {
        var general = plan.General;
        var disk = plan.DiskAndPe;
        var virtIo = plan.AccountsAndNetwork.VirtIoGuestTools;
        var custom = disk.CustomDiskpartScript.Trim().Length > 0;

        var compact = disk.CompactOs ? " /Compact" : "";
        s.Step("Applying Windows image to the target disk");
        s.Line($"dism.exe /Apply-Image /ImageFile:%IMAGE_FILE% %SWM_PARAM% %IMG_PARAM% /ApplyDir:W:\\{compact} || call :fail \"dism.exe encountered an error.\"");
        s.Block("""
            set "TARGET_READY=1"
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

        s.Step("Configuring the new installation");
        var keepsRecovery = custom
            ? RecoveryMarkers.Any(k => disk.CustomDiskpartScript.Contains(k, StringComparison.OrdinalIgnoreCase))
            : disk.Recovery == UnattendRecoveryMode.Partition;
        if (!keepsRecovery)
        {
            s.Line("call :print \"Deleting winre.wim file to avoid creation of recovery partition\"");
            s.Line(@"del W:\Windows\System32\Recovery\winre.wim");
        }

        s.Block("""
            call :print "Copying answer file to target disk"
            mkdir W:\Windows\Panther
            copy %XML_FILE% W:\Windows\Panther\unattend.xml || call :fail "Could not copy the answer file."
            if defined PEDRIVERS_FOLDER (
                call :print "Adding drivers from %PEDRIVERS_FOLDER% to new installation"
                dism.exe /Add-Driver /Image:W:\ /Driver:"%PEDRIVERS_FOLDER%" /Recurse || call :warn "Some drivers were not added."
            )
            """);
        UnattendPeDrivers.Append(s, disk.DriverPaths, offlineImage: true);

        if (virtIo)
        {
            s.Block("""
                if defined VIRTIO_DRIVE (
                    call :print "Adding VirtIO drivers from %VIRTIO_DRIVE% to new installation"
                    dism.exe /Add-Driver /Image:W:\ /Driver:"%VIRTIO_DRIVE%\vioscsi\w%OS_VERSION%\%PROCESSOR_ARCHITECTURE%\vioscsi.inf" || call :warn "A VirtIO driver was not added."
                    dism.exe /Add-Driver /Image:W:\ /Driver:"%VIRTIO_DRIVE%\viostor\w%OS_VERSION%\%PROCESSOR_ARCHITECTURE%\viostor.inf" || call :warn "A VirtIO driver was not added."
                    dism.exe /Add-Driver /Image:W:\ /Driver:"%VIRTIO_DRIVE%\NetKVM\w%OS_VERSION%\%PROCESSOR_ARCHITECTURE%\netkvm.inf" || call :warn "A VirtIO driver was not added."
                )
                """);
        }

        if (general.TimeZone.Length > 0)
        {
            s.Line("call :print \"Setting time zone\"");
            s.Line($"dism.exe /Image:W:\\ /Set-TimeZone:\"{general.TimeZone}\" || call :warn \"Could not set the time zone.\"");
        }
    }
}
