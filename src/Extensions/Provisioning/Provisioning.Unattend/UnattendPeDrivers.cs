// Adaptado de unattend-generator (modifier/Disk.cs, CommandBuilder e EchoProcessor).
// Copyright (c) 2024-2026 Christoph Schneegans. MIT License.
namespace WinProvision.Providers.Provisioning.Unattend;

internal static class UnattendPeDrivers
{
    /// <summary>
    /// Drivers extras configurados: <c>drvload</c> no PE em execução ou, com <paramref name="offlineImage"/>,
    /// <c>DISM /Add-Driver</c> na imagem já aplicada em <c>W:\</c>.
    /// </summary>
    public static void Append(UnattendPeScript s, IReadOnlyList<string> driverPaths, bool offlineImage)
    {
        if (driverPaths.Count == 0)
            return;

        s.Line(offlineImage
            ? "call :print \"Adding configured extra drivers to new installation\""
            : "call :print \"Loading configured extra drivers\"");
        foreach (var driverPath in driverPaths)
        {
            if (offlineImage)
            {
                s.Line("set \"DRIVER_RECURSE=\"");
                s.Line($"if exist \"{driverPath}\\*\" set \"DRIVER_RECURSE=/Recurse\"");
                s.Line($"dism.exe /Add-Driver /Image:W:\\ /Driver:\"{driverPath}\" %DRIVER_RECURSE%");
            }
            else
            {
                s.Line($"if exist \"{driverPath}\\*\" (");
                s.Line($"    for /R \"{driverPath}\" %%f IN (*.inf) do drvload.exe \"%%f\"");
                s.Line($") else drvload.exe \"{driverPath}\"");
            }
        }
    }
}
