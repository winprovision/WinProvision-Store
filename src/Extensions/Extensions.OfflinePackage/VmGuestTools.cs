using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Win32;
using WinProvision.Contracts.Operations;
using WinProvision.Core.Process;
using WinProvision.Core.Storage;

namespace WinProvision.Extensions.OfflinePackage;

/// <summary>
/// Ferramentas de convidado da máquina virtual (VirtualBox, VMware, VirtIO e Parallels), instaladas pelo
/// <c>collection apply</c>. Só vale o que o hipervisor detectado pede e que esteja num CD/DVD: conectar a imagem das
/// ferramentas à VM é a escolha de quem a usa, e um pendrive com o mesmo nome de arquivo não é executado.
/// </summary>
public sealed class VmGuestTools(
    IRegistryService registry,
    IProcessRunner processes,
    Func<IEnumerable<string>>? cdRoots = null,
    Func<string, string?>? productName = null)
{
    private const string BiosKey = @"HARDWARE\DESCRIPTION\System\BIOS";

    private readonly Func<IEnumerable<string>> _cdRoots = cdRoots ?? ReadyCdRoots;
    private readonly Func<string, string?> _productName = productName ?? (path => FileVersionInfo.GetVersionInfo(path).ProductName);

    /// <summary>O instalador encontrado: nome para o relatório e os comandos, em ordem.</summary>
    public sealed record Installer(string Name, IReadOnlyList<(string File, string[] Arguments)> Commands);

    /// <summary>Nulo fora de uma máquina virtual conhecida ou sem a imagem das ferramentas conectada.</summary>
    public Installer? Find()
    {
        var bios = $"{Bios("SystemManufacturer")} {Bios("SystemProductName")}";
        bool Is(params string[] marks) => marks.Any(mark => bios.Contains(mark, StringComparison.OrdinalIgnoreCase));

        foreach (var root in _cdRoots())
        {
            string At(string file) => Path.Combine(root, file);

            if (Is("VirtualBox", "innotek") && File.Exists(At("VBoxWindowsAdditions.exe")))
            {
                var certificates = At(@"cert\vbox*.cer");
                return new("VirtualBox Guest Additions",
                [
                    (At(@"cert\VBoxCertUtil.exe"), ["add-trusted-publisher", certificates, "--root", certificates]),
                    (At("VBoxWindowsAdditions.exe"), ["/with_wddm", "/S"]),
                ]);
            }

            if (Is("VMware") && File.Exists(At("setup.exe")) && _productName(At("setup.exe")) == "VMware Tools")
                return new("VMware Tools", [(At("setup.exe"), ["/s", "/v", "/qn", "REBOOT=R"])]);

            if (Is("QEMU", "KVM", "Red Hat", "oVirt") && File.Exists(At("virtio-win-guest-tools.exe")))
                return new("VirtIO Guest Tools", [(At("virtio-win-guest-tools.exe"), ["/passive", "/norestart"])]);

            if (Is("Parallels") && File.Exists(At("PTAgent.exe")))
                return new("Parallels Tools", [(At("PTAgent.exe"), ["/install_silent"])]);
        }

        return null;
    }

    public async Task<OperationResult> InstallAsync(Installer installer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(installer);
        try
        {
            var reboot = false;
            foreach (var (file, arguments) in installer.Commands)
            {
                var run = await processes.RunAsync(new ProcessRunOptions(file, arguments, Timeout: TimeSpan.FromMinutes(15)), cancellationToken)
                    .ConfigureAwait(false);
                if (run.TimedOut)
                    return OperationResult.Fail(OperationErrorCode.ProcessNonZeroExit, $"'{Path.GetFileName(file)}' passou do tempo limite.");
                // 3010 e 1641: instalado, falta reiniciar.
                if (run.ExitCode is 3010 or 1641)
                    reboot = true;
                else if (run.ExitCode != 0)
                    return OperationResult.Fail(OperationErrorCode.ProcessNonZeroExit,
                        $"'{Path.GetFileName(file)}' terminou com código {run.ExitCode}.", run.ExitCode);
            }

            return OperationResult.Ok(reboot ? "instalado; reinicie o computador." : null);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException or TimeoutException)
        {
            return OperationResult.Fail(OperationErrorCode.ProcessNonZeroExit, ex.Message);
        }
    }

    private string Bios(string name) => registry.GetString(RegistryHive.LocalMachine, BiosKey, name) ?? "";

    private static IEnumerable<string> ReadyCdRoots() =>
        DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.CDRom && d.IsReady).Select(d => d.RootDirectory.FullName).ToArray();
}
