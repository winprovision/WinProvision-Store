using WixToolset.BootstrapperApplicationApi;

namespace WinProvision.Setup.Ui;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        var ba = new WinProvisionBootstrapperApplication();
        ManagedBootstrapperApplication.Run(ba);
        return ba.ExitCode;
    }
}
