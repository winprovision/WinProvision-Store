using System.Text.RegularExpressions;
using WinProvision.Providers.PowerShell.Interop;
using Xunit;

namespace WinProvision.Providers.Tests;

public sealed class WindowsPowerShellModulePathTests
{
    [Theory]
    [InlineData(@"C:\Program Files\PowerShell\7\Modules", true)]
    [InlineData(@"C:\Users\a\Documents\PowerShell\Modules", true)]
    [InlineData(@"c:\program files\windowsapps\microsoft.powershell_7.7.1.0_x64__8wekyb3d8bbwe\Modules", true)]
    [InlineData(@"C:\Program Files\WindowsPowerShell\Modules", false)]
    [InlineData(@"C:\Windows\system32\WindowsPowerShell\v1.0\Modules", false)]
    public void FiltersOnlyPowerShell7ModuleFolders(string path, bool removed) =>
        Assert.Equal(removed, Regex.IsMatch(path, WindowsPowerShellHost.ForeignModulePath, RegexOptions.IgnoreCase));
}
