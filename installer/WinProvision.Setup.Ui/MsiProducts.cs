using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace WinProvision.Setup.Ui;

/// <summary>
/// Desinstalação pelo próprio Windows Installer: o Burn não remove pacotes <c>Permanent</c>, mesmo quando o BA pede.
/// </summary>
internal static class MsiProducts
{
    public static IReadOnlyList<string> Installed(string upgradeCode)
    {
        var products = new List<string>();
        var buffer = new StringBuilder(39);
        for (var index = 0; MsiEnumRelatedProducts(upgradeCode, 0, index, buffer) == 0; index++)
        {
            products.Add(buffer.ToString());
        }

        return products;
    }

    /// <summary>Remove um produto e devolve o código do <c>msiexec</c>. Com interface, o próprio Windows pede o UAC.</summary>
    public static int Uninstall(string productCode, bool silent)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe"));
        foreach (var argument in SetupLogic.UninstallArguments(productCode, silent))
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info) ?? throw new InvalidOperationException("msiexec não iniciou.");
        process.WaitForExit();
        return process.ExitCode;
    }

    [DllImport("msi.dll", CharSet = CharSet.Unicode, EntryPoint = "MsiEnumRelatedProductsW")]
    private static extern int MsiEnumRelatedProducts(string upgradeCode, int reserved, int index, StringBuilder productCode);
}
