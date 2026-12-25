using System.Net;
using System.Text;
using WinProvision.Platform.LanDistribution;
using Xunit;

namespace WinProvision.Platform.Tests;

public sealed class LanHttpRequestTests
{
    private static CancellationToken TestToken() => new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token;

    private static MemoryStream Bytes(string ascii) => new(Encoding.ASCII.GetBytes(ascii));

    private sealed class OneByteStream(byte[] data) : Stream
    {
        private int _position;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            if (_position >= data.Length || buffer.IsEmpty)
                return 0;
            buffer[0] = data[_position++];
            return 1;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Read(buffer.Span));
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task ReadsValidRequestWithContentLengthAndBodyInSameBuffer()
    {
        using var stream = Bytes("POST /api/upload?id=42 HTTP/1.1\r\nHost: localhost\r\nContent-Length: 5\r\n\r\nhello");
        var req = await LanHttpRequest.ReadAsync(stream, IPAddress.Loopback, TestToken());

        Assert.Equal("POST", req.Method);
        Assert.Equal("/api/upload", req.Path);
        Assert.Equal("42", req.Query["id"]);
        Assert.Equal(5, req.ContentLength);
        Assert.False(req.Body.IsChunked);
        Assert.Equal(IPAddress.Loopback, req.RemoteAddress);
        Assert.Equal("hello", Encoding.ASCII.GetString(await req.Body.ReadAllAsync(100, TestToken())));
    }

    [Fact]
    public async Task ReadsValidChunkedRequestOneByteAtATime()
    {
        const string raw = "POST /chunked HTTP/1.1\r\nTransfer-Encoding: chunked\r\n\r\n5;ext=1\r\nhello\r\n6\r\n world\r\n0\r\nX-Trailer: ok\r\n\r\n";
        using var stream = new OneByteStream(Encoding.ASCII.GetBytes(raw));
        var req = await LanHttpRequest.ReadAsync(stream, IPAddress.Loopback, TestToken());

        Assert.True(req.Body.IsChunked);
        Assert.Equal(-1, req.ContentLength);
        Assert.Equal("hello world", Encoding.ASCII.GetString(await req.Body.ReadAllAsync(100, TestToken())));
    }

    [Fact]
    public async Task ReadsValidRequestWithoutBody()
    {
        using var stream = Bytes("GET /api/info HTTP/1.1\r\nHost: localhost\r\n\r\n");
        var req = await LanHttpRequest.ReadAsync(stream, null, TestToken());

        Assert.Equal("GET", req.Method);
        Assert.Equal("/api/info", req.Path);
        Assert.Equal(-1, req.ContentLength);
        Assert.Empty(await req.Body.ReadAllAsync(100, TestToken()));
    }

    [Fact]
    public async Task RejectsHeadersLargerThan16KbWith431()
    {
        var raw = "GET / HTTP/1.1\r\nX-Big: " + new string('a', 17 * 1024) + "\r\n\r\n";
        using var stream = Bytes(raw);
        var ex = await Assert.ThrowsAsync<LanHttpException>(() => LanHttpRequest.ReadAsync(stream, null, TestToken()));
        Assert.Equal(431, ex.StatusCode);
    }

    [Theory]
    [InlineData("INVALID\r\n\r\n")]
    [InlineData("GET / HTTP/2.0\r\n\r\n")]
    [InlineData("GET no-slash HTTP/1.1\r\n\r\n")]
    [InlineData("GET / HTTP/1.1\r\nBadHeaderNoColon\r\n\r\n")]
    [InlineData("GET / HTTP/1.1\r\n:empty-name\r\n\r\n")]
    public async Task RejectsMalformedRequestLineOrHeaderWith400(string raw)
    {
        using var stream = Bytes(raw);
        var ex = await Assert.ThrowsAsync<LanHttpException>(() => LanHttpRequest.ReadAsync(stream, null, TestToken()));
        Assert.Equal(400, ex.StatusCode);
    }

    [Theory]
    [InlineData("Content-Length: -1")]
    [InlineData("Content-Length: 12abc")]
    [InlineData("Content-Length: 99999999999999999999999999")]
    [InlineData("Content-Length: 5\r\nContent-Length: 10")]
    [InlineData("Content-Length: 5\r\nTransfer-Encoding: chunked")]
    public async Task RejectsInvalidConflictingOrAmbiguousContentLengthWith400(string headers)
    {
        using var stream = Bytes($"POST / HTTP/1.1\r\n{headers}\r\n\r\n");
        var ex = await Assert.ThrowsAsync<LanHttpException>(() => LanHttpRequest.ReadAsync(stream, null, TestToken()));
        Assert.Equal(400, ex.StatusCode);
    }

    [Fact]
    public async Task RejectsUnsupportedTransferEncodingWith501()
    {
        using var stream = Bytes("POST / HTTP/1.1\r\nTransfer-Encoding: gzip\r\n\r\n");
        var ex = await Assert.ThrowsAsync<LanHttpException>(() => LanHttpRequest.ReadAsync(stream, null, TestToken()));
        Assert.Equal(501, ex.StatusCode);
    }

    [Theory]
    [InlineData("ZZ\r\nabc\r\n0\r\n\r\n")]
    [InlineData("-1\r\n0\r\n\r\n")]
    [InlineData("FFFFFFFFFFFFFFFF\r\n0\r\n\r\n")]
    public async Task RejectsInvalidChunkSizeWith400(string chunkedBody)
    {
        using var stream = Bytes($"POST / HTTP/1.1\r\nTransfer-Encoding: chunked\r\n\r\n{chunkedBody}");
        var req = await LanHttpRequest.ReadAsync(stream, null, TestToken());
        var ex = await Assert.ThrowsAsync<LanHttpException>(() => req.Body.ReadAllAsync(1024, TestToken()));
        Assert.Equal(400, ex.StatusCode);
    }

    [Fact]
    public async Task RejectsChunkLineLongerThan256With400()
    {
        var chunkedBody = "5;" + new string('x', 300) + "\r\nhello\r\n0\r\n\r\n";
        using var stream = Bytes($"POST / HTTP/1.1\r\nTransfer-Encoding: chunked\r\n\r\n{chunkedBody}");
        var req = await LanHttpRequest.ReadAsync(stream, null, TestToken());
        var ex = await Assert.ThrowsAsync<LanHttpException>(() => req.Body.ReadAllAsync(1024, TestToken()));
        Assert.Equal(400, ex.StatusCode);
    }

    [Fact]
    public async Task RejectsMoreThan32TrailersWith400()
    {
        var trailers = string.Concat(Enumerable.Range(0, 34).Select(i => $"X-T{i}: v\r\n"));
        using var stream = Bytes($"POST / HTTP/1.1\r\nTransfer-Encoding: chunked\r\n\r\n0\r\n{trailers}\r\n");
        var req = await LanHttpRequest.ReadAsync(stream, null, TestToken());
        var ex = await Assert.ThrowsAsync<LanHttpException>(() => req.Body.ReadAllAsync(1024, TestToken()));
        Assert.Equal(400, ex.StatusCode);
    }

    [Fact]
    public async Task ThrowsEndOfStreamWhenBodyEndsPrematurely()
    {
        using var stream = Bytes("POST / HTTP/1.1\r\nContent-Length: 10\r\n\r\nshort");
        var req = await LanHttpRequest.ReadAsync(stream, null, TestToken());
        await Assert.ThrowsAsync<EndOfStreamException>(() => req.Body.ReadAllAsync(100, TestToken()));

        using var chunkedStream = Bytes("POST / HTTP/1.1\r\nTransfer-Encoding: chunked\r\n\r\nA\r\nshort");
        var chunkedReq = await LanHttpRequest.ReadAsync(chunkedStream, null, TestToken());
        await Assert.ThrowsAsync<EndOfStreamException>(() => chunkedReq.Body.ReadAllAsync(100, TestToken()));
    }

    [Fact]
    public async Task ReadAllAsyncRejectsBodyAboveLimitInBothFormatsWith413()
    {
        using var fixedStream = Bytes("POST / HTTP/1.1\r\nContent-Length: 6\r\n\r\n123456");
        var fixedReq = await LanHttpRequest.ReadAsync(fixedStream, null, TestToken());
        var fixedEx = await Assert.ThrowsAsync<LanHttpException>(() => fixedReq.Body.ReadAllAsync(5, TestToken()));
        Assert.Equal(413, fixedEx.StatusCode);

        using var chunkedStream = Bytes("POST / HTTP/1.1\r\nTransfer-Encoding: chunked\r\n\r\n6\r\n123456\r\n0\r\n\r\n");
        var chunkedReq = await LanHttpRequest.ReadAsync(chunkedStream, null, TestToken());
        var chunkedEx = await Assert.ThrowsAsync<LanHttpException>(() => chunkedReq.Body.ReadAllAsync(5, TestToken()));
        Assert.Equal(413, chunkedEx.StatusCode);
    }

    [Fact]
    public async Task DiscardAsyncConsumesPendingBodyWithinLimit()
    {
        using var stream = Bytes("POST / HTTP/1.1\r\nContent-Length: 5\r\n\r\nhello");
        var req = await LanHttpRequest.ReadAsync(stream, null, TestToken());
        await req.Body.DiscardAsync(10, TestToken());
        Assert.Empty(await req.Body.ReadAllAsync(10, TestToken()));
    }

    [Fact]
    public async Task ParsesQueryWithMalformedPercentRepeatedKeyAndEmptyValue()
    {
        using var stream = Bytes("GET /p?a=1&a=2&empty=&flag&bad=%ZZ HTTP/1.1\r\n\r\n");
        var req = await LanHttpRequest.ReadAsync(stream, null, TestToken());

        Assert.Equal("2", req.Query["a"]);
        Assert.Equal(string.Empty, req.Query["empty"]);
        Assert.Equal(string.Empty, req.Query["flag"]);
        Assert.Equal("%ZZ", req.Query["bad"]);
    }
}
