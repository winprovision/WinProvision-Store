using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Extensions.WinPe;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WinPeMediaStagerTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("winpe-media-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private WinPeWorkspace Workspace()
    {
        var media = Directory.CreateDirectory(Path.Combine(_root, "media")).FullName;
        return new WinPeWorkspace(_root, media, Path.Combine(media, "sources", "boot.wim"));
    }

    private string Esd()
    {
        var path = Path.Combine(_root, "win.esd");
        File.WriteAllBytes(path, [1, 2, 3]);
        return path;
    }

    [Fact]
    public async Task StageAsyncCopiesImageAndAnswerFile()
    {
        var workspace = Workspace();

        var result = await new WinPeMediaStager().StageAsync(workspace, Esd(), "<x/>"u8.ToArray());

        Assert.True(result.IsSuccess);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(workspace.MediaPath, "sources", "install.esd")));
        Assert.Equal("<x/>", File.ReadAllText(Path.Combine(workspace.MediaPath, "autounattend.xml")));
    }

    [Fact]
    public async Task StageAsyncRemovesPartialFilesWhenCancelled()
    {
        var workspace = Workspace();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new WinPeMediaStager()
            .StageAsync(workspace, Esd(), "<x/>"u8.ToArray(), cancellationToken: new CancellationToken(canceled: true)));

        Assert.False(File.Exists(Path.Combine(workspace.MediaPath, "sources", "install.esd")));
    }

    [Fact]
    public async Task StageAsyncRejectsMissingImage()
    {
        var result = await new WinPeMediaStager()
            .StageAsync(Workspace(), Path.Combine(_root, "nada.esd"), "<x/>"u8.ToArray());

        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
    }
}
