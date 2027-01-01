using Microsoft.Win32;
using WinProvision.Contracts.Operations;
using WinProvision.Core.Storage;
using WinProvision.Providers.Provisioning.Profile;

namespace Provisioning.Profile.Tests;

internal sealed class FakeRegistry : IRegistryService
{
    public Dictionary<string, object> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
    public int Writes { get; private set; }
    public RegistryHive? DenyHive { get; set; }
    public string? DenyKey { get; set; }
    public string? DenyValue { get; set; }

    public string? DenyRead { get; set; }

    private static string K(RegistryHive hive, string subKey, string name) => $"{hive}\\{subKey}\\{name}";
    public object? Get(string subKey, string name) => Values.GetValueOrDefault(K(RegistryHive.CurrentUser, subKey, name));
    public object? Get(RegistryHive hive, string subKey, string name) => Values.GetValueOrDefault(K(hive, subKey, name));
    public string? GetString(RegistryHive hive, string subKey, string valueName, RegistryView view = RegistryView.Default) =>
        subKey == DenyRead ? throw new System.Security.SecurityException() : Values.GetValueOrDefault(K(hive, subKey, valueName))?.ToString();
    public void SetString(RegistryHive hive, string subKey, string valueName, string value, RegistryView view = RegistryView.Default) => Set(hive, subKey, valueName, value);
    public void SetDWord(RegistryHive hive, string subKey, string valueName, int value, RegistryView view = RegistryView.Default) => Set(hive, subKey, valueName, value);
    public void DeleteValue(RegistryHive hive, string subKey, string valueName, RegistryView view = RegistryView.Default) { Writes++; Values.Remove(K(hive, subKey, valueName)); }
    public IReadOnlyList<string> GetSubKeyNames(RegistryHive hive, string subKey, RegistryView view = RegistryView.Default) => [];

    private void Set(RegistryHive hive, string subKey, string valueName, object value)
    {
        if (hive == DenyHive || subKey == DenyKey || valueName == DenyValue)
            throw new UnauthorizedAccessException();
        Writes++;
        Values[K(hive, subKey, valueName)] = value;
    }
}

internal sealed class FakeDesktop : IDesktopShell
{
    public List<string> Calls { get; } = [];
    public OperationResult SetWallpaper(string imagePath) { Calls.Add($"single:{imagePath}"); return OperationResult.Ok(); }
    public OperationResult SetSlideshow(string folder, WallpaperFit fit, TimeSpan interval, bool shuffle) { Calls.Add($"slideshow:{folder}:{interval.TotalMinutes}:{shuffle}"); return OperationResult.Ok(); }
    public void NotifyThemeChanged() => Calls.Add("theme");
    public void NotifyTaskbarChanged() => Calls.Add("taskbar");
    public OperationResult SetTaskbarAutoHide(bool autoHide) { Calls.Add($"autohide:{autoHide}"); return OperationResult.Ok(); }
    public void RefreshExplorer() => Calls.Add("refresh-explorer");
}

internal sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("wp-profile-").FullName;
    public string Write(string name, string content)
    {
        var file = System.IO.Path.Combine(Path, name);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
        return file;
    }
    public void Dispose() => Directory.Delete(Path, recursive: true);
}
