// Estrutura e comandos adaptados de unattend-generator (modifier/*.cs).
// Copyright (c) 2024-2026 Christoph Schneegans. MIT License.

namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Instaladores de VirtualBox, VMware, VirtIO e Parallels no primeiro logon.</summary>
internal static class UnattendGuestToolsBuilder
{
    internal static void AddSteps(UnattendBuildContext c)
    {
        void Install(string name, string file, string arguments, string missing) => c.FirstLogon.InvokeFile(c.Embed(name, $$"""
            foreach( $letter in 'DEFGHIJKLMNOPQRSTUVWXYZ'.ToCharArray() ) {
                $exe = "${letter}:\{{file}}";
                if( Test-Path -LiteralPath $exe ) {
                    Start-Process -FilePath $exe -ArgumentList {{arguments}} -Wait;
                    return;
                }
            }
            '{{missing}}';
            """));

        if (c.Accounts.VirtualBoxGuestAdditions)
        {
            c.FirstLogon.InvokeFile(c.Embed("VBoxGuestAdditions.ps1", """
                foreach( $letter in 'DEFGHIJKLMNOPQRSTUVWXYZ'.ToCharArray() ) {
                    $exe = "${letter}:\VBoxWindowsAdditions.exe";
                    if( Test-Path -LiteralPath $exe ) {
                        $certs = "${letter}:\cert";
                        Start-Process -FilePath "${certs}\VBoxCertUtil.exe" -ArgumentList "add-trusted-publisher ${certs}\vbox*.cer", "--root ${certs}\vbox*.cer" -Wait;
                        Start-Process -FilePath $exe -ArgumentList '/with_wddm', '/S' -Wait;
                        return;
                    }
                }
                'VBoxGuestAdditions.iso is not attached to this VM.';
                """));
        }

        if (c.Accounts.VmwareTools)
        {
            c.FirstLogon.InvokeFile(c.Embed("VMwareTools.ps1", """
                foreach( $letter in 'DEFGHIJKLMNOPQRSTUVWXYZ'.ToCharArray() ) {
                    $exe = "${letter}:\setup.exe";
                    if( ( Get-Item -LiteralPath $exe -ErrorAction 'SilentlyContinue' ).VersionInfo.ProductName -eq 'VMware Tools' ) {
                        Start-Process -FilePath $exe -ArgumentList '/s /v /qn REBOOT=R' -Wait;
                        return;
                    }
                }
                'VMware Tools image (windows.iso) is not attached to this VM.';
                """));
        }

        if (c.Accounts.VirtIoGuestTools)
            Install("VirtIoGuestTools.ps1", "virtio-win-guest-tools.exe", "'/passive', '/norestart'", "VirtIO Guest Tools image is not attached to this VM.");
        if (c.Accounts.ParallelsTools)
            Install("ParallelsTools.ps1", "PTAgent.exe", "'/install_silent'", "Parallels Tools image is not attached to this VM.");
    }
}
