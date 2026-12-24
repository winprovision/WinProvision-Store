using WinProvision.Core.Storage;
using Xunit;

namespace WinProvision.Core.Tests;

public sealed class ArpUniqueEntryTests
{
    private static readonly (string, string, string?)[] Entries =
    [
        (@"ARP\Machine\X64\Foo", "Foo App (x64)", "1.0"),
        (@"ARP\User\X64\Bar", "Bar", "2.0"),
        (@"ARP\User\X86\Bar", "Bar", "2.0"),
        (@"ARP\Machine\X64\Twin", "Twin (x64)", "1.0"),
        (@"ARP\Machine\X86\Twin", "Twin (x86)", "1.0"),
    ];

    [Theory]
    [InlineData("Foo App", "1.0", @"ARP\Machine\X64\Foo")]
    [InlineData("Foo App", "9.9", null)]
    [InlineData("Bar", null, @"ARP\User\X64\Bar")]
    [InlineData("Twin", "1.0", null)]
    [InlineData("Foo", "1.0", null)]
    public void ReturnsOnlyAnUnambiguousEntry(string name, string? version, string? expected) =>
        Assert.Equal(expected, ArpRegistryReader.SelectUnique(Entries, name, version));
}
