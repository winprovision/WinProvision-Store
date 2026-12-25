using WinProvision.Platform.CloudBackup;
using Xunit;

namespace WinProvision.Platform.Tests;

public sealed class LocalBackupManagerTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "wp-bkp-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_temp))
            Directory.Delete(_temp, recursive: true);
    }

    [Fact]
    public async Task SavesTimestampedAndSingleBackupsAndListsThem()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var now = new DateTime(2026, 4, 1, 10, 20, 30, DateTimeKind.Utc);

        string single = await LocalBackupManager.SaveAsync(_temp, "pc", timestamping: false, "v1", now, cts.Token);
        Assert.True(File.Exists(single));
        string overwritten = await LocalBackupManager.SaveAsync(_temp, "pc", timestamping: false, "v2", now, cts.Token);
        Assert.Equal(single, overwritten);
        Assert.Equal("v2", await File.ReadAllTextAsync(single, cts.Token));

        string first = await LocalBackupManager.SaveAsync(_temp, "pc", timestamping: true, "a", now, cts.Token);
        string second = await LocalBackupManager.SaveAsync(_temp, "pc", timestamping: true, "b", now, cts.Token);
        Assert.NotEqual(first, second);
        Assert.EndsWith("(2).ubundle", second, StringComparison.Ordinal);

        IReadOnlyList<LocalBackupInfo> list = LocalBackupManager.List(_temp);
        Assert.Equal(3, list.Count);
    }

    [Fact]
    public async Task ApplyRetentionOnlyDeletesMatchingTimestampedBackups()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Directory.CreateDirectory(_temp);

        string unrelatedTxt = Path.Combine(_temp, "notes.txt");
        string otherBackup = Path.Combine(_temp, "other 2020-01-01 00-00-00.ubundle");
        string untimestamped = Path.Combine(_temp, "pc.ubundle");
        string malformedDate = Path.Combine(_temp, "pc not-a-date.ubundle");
        await File.WriteAllTextAsync(unrelatedTxt, "keep", cts.Token);
        await File.WriteAllTextAsync(otherBackup, "keep", cts.Token);
        await File.WriteAllTextAsync(untimestamped, "keep", cts.Token);
        await File.WriteAllTextAsync(malformedDate, "keep", cts.Token);

        var t0 = new DateTime(2026, 4, 1, 10, 0, 0, DateTimeKind.Utc);
        string b1 = await LocalBackupManager.SaveAsync(_temp, "pc", true, "1", t0, cts.Token);
        string b2 = await LocalBackupManager.SaveAsync(_temp, "pc", true, "2", t0.AddMinutes(1), cts.Token);
        string b3 = await LocalBackupManager.SaveAsync(_temp, "pc", true, "3", t0.AddMinutes(2), cts.Token);

        int deleted = LocalBackupManager.ApplyRetention(_temp, "pc", keep: 2);
        Assert.Equal(1, deleted);
        Assert.False(File.Exists(b1));
        Assert.True(File.Exists(b2));
        Assert.True(File.Exists(b3));

        // Nenhum arquivo fora do padrão de backup daquele nome é tocado.
        Assert.True(File.Exists(unrelatedTxt));
        Assert.True(File.Exists(otherBackup));
        Assert.True(File.Exists(untimestamped));
        Assert.True(File.Exists(malformedDate));
    }

    [Fact]
    public void ApplyRetentionReturnsZeroWhenKeepIsNonPositiveOrDirectoryMissing()
    {
        Assert.Equal(0, LocalBackupManager.ApplyRetention(Path.Combine(_temp, "missing"), "pc", 5));
        Assert.Equal(0, LocalBackupManager.ApplyRetention(_temp, "pc", 0));
        Assert.Empty(LocalBackupManager.List(Path.Combine(_temp, "missing")));
    }
}
