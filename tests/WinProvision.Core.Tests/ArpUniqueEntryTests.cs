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

    [Theory]
    [InlineData("LocalSend version 1.17.0", "1.17.0", "1.17.0", true)]
    [InlineData("LocalSend versão 1.17.0", "1.17.0", "1.17.0", true)]
    [InlineData("LocalSend 1.17.0 (64-bit)", "1.17.0", "1.17.0", true)]
    [InlineData("LocalSend version 1.17.0", "1.17.0", "1.16.1", false)]
    [InlineData("LocalSend version 1.17.0", "1.17.0", null, false)]
    [InlineData("LocalSend Helper 1.17.0", "1.17.0", "1.17.0", false)] // outro programa
    public void AcceptsTheVersionInTheRegisteredName(string registered, string registeredVersion, string? wanted, bool expected) =>
        Assert.Equal(expected ? @"ARP\Machine\X64\L" : null, ArpRegistryReader.SelectUniqueVersioned(
            [(@"ARP\Machine\X64\L", registered, registeredVersion)], "LocalSend", wanted));

    [Fact]
    public void AVersionedNameIsNotGuessedWhenThereAreTwoCopiesOrAnExactName()
    {
        (string, string, string?) machine = (@"ARP\Machine\X64\L", "LocalSend version 1.17.0", "1.17.0");
        Assert.Null(ArpRegistryReader.SelectUniqueVersioned(
            [machine, (@"ARP\User\X64\L", "LocalSend version 1.17.0", "1.17.0")], "LocalSend", "1.17.0"));
        Assert.Null(ArpRegistryReader.SelectUniqueVersioned(
            [machine, (@"ARP\Machine\X64\M", "LocalSend", "1.16.1")], "LocalSend", "1.17.0"));
    }
}
