using WinProvision.Gui.Features.Provisioning;
using Xunit;

namespace WinProvision.Gui.Tests;

public sealed class ProvisioningLibraryWriteTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("wp-write-").FullName;

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_directory, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_directory, recursive: true);
    }

    private (ProvisioningLibrary Library, ProfileEntry Entry) Saved()
    {
        var library = new ProvisioningLibrary(_directory);
        var entry = library.Entries[0];
        library.Save(entry);
        return (library, entry);
    }

    [Fact]
    public void SaveOverwritesReadOnlyFiles()
    {
        var (library, entry) = Saved();
        File.WriteAllText(entry.Path + ".partial", "resto");
        File.SetAttributes(entry.Path, FileAttributes.ReadOnly);
        File.SetAttributes(entry.Path + ".partial", FileAttributes.ReadOnly);
        File.SetAttributes(Path.Combine(_directory, "library.state"), FileAttributes.ReadOnly);
        entry.Profile.Metadata!.Name = "Novo";

        library.Save(entry);

        Assert.Contains("Novo", File.ReadAllText(entry.Path), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SaveWaitsForAReaderToReleaseTheFile()
    {
        var (library, entry) = Saved();
        // Como a sincronização lendo o perfil na hora em que o usuário o edita.
        var reader = new FileStream(entry.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var release = Task.Run(async () =>
        {
            await Task.Delay(150);
            await reader.DisposeAsync();
        });
        entry.Profile.Metadata!.Name = "Novo";

        library.Save(entry);
        await release;

        Assert.Contains("Novo", File.ReadAllText(entry.Path), StringComparison.Ordinal);
    }

    [Fact]
    public void ImportedImageIsNotReadOnly()
    {
        var (library, entry) = Saved();
        var source = Path.Combine(_directory, "foto.jpg");
        File.WriteAllText(source, "a");
        File.SetAttributes(source, FileAttributes.ReadOnly);

        var item = library.ImportImage(entry, source);

        Assert.False(File.GetAttributes(Path.Combine(_directory, item.RelativePath!)).HasFlag(FileAttributes.ReadOnly));
    }
}
