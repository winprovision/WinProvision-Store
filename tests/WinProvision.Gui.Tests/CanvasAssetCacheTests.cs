using System.Net;
using WinProvision.Gui.Features.Provisioning;
using Xunit;

namespace WinProvision.Gui.Tests;

public sealed class CanvasAssetCacheTests : IDisposable
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1];
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "canvas-" + Guid.NewGuid().ToString("N"));

    private sealed class Handler(Func<Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public int Calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            return respond();
        }
    }

    private static HttpResponseMessage Ok(byte[] body) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };

    private CanvasAssetCache Cache(Handler handler) => new(new HttpClient(handler), _directory);

    [Fact]
    public async Task Downloads_once_for_concurrent_requests_and_reuses_the_disk_cache()
    {
        var gate = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new Handler(() => gate.Task);
        var cache = Cache(handler);

        var first = cache.GetFileAsync("sistema/start-dark.png");
        var second = cache.GetFileAsync("sistema/start-dark.png");
        gate.SetResult(Ok(Png));

        var path = await first;
        Assert.Equal(path, await second);
        Assert.Equal(Png, await File.ReadAllBytesAsync(path!));
        Assert.Equal(path, await Cache(handler).GetFileAsync("sistema/start-dark.png"));
        Assert.Equal(1, handler.Calls);
        Assert.Single(Directory.GetFiles(_directory, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Failures_return_null_leave_no_file_and_are_retried()
    {
        var responses = new Queue<Func<HttpResponseMessage>>(
        [
            () => throw new HttpRequestException("offline"),
            () => new HttpResponseMessage(HttpStatusCode.NotFound),
            () => Ok("<html>"u8.ToArray()),
            () => Ok(Png),
        ]);
        var cache = Cache(new Handler(() => Task.FromResult(responses.Dequeue()())));

        for (var i = 0; i < 3; i++)
            Assert.Null(await cache.GetFileAsync("a.png"));
        Assert.False(File.Exists(Path.Combine(_directory, "a.png")));
        Assert.NotNull(await cache.GetFileAsync("a.png"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }
}
