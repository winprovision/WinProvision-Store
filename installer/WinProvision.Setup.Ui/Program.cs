using WixToolset.BootstrapperApplicationApi;

namespace WinProvision.Setup.Ui;

internal static class Program
{
    // O host nativo do WiX 5 (mbanative.dll) exige a thread principal em MTA; a UI Avalonia sobe em uma thread STA própria.
    [MTAThread]
    private static int Main()
    {
        var ba = new WinProvisionBootstrapperApplication();
        ManagedBootstrapperApplication.Run(ba);
        return ba.ExitCode;
    }
}
