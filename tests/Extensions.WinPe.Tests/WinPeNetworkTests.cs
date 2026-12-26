using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Process;
using WinProvision.Extensions.WinPe.Network;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WinPeNetworkTests
{
    [Fact]
    public void ProxyConfiguratorValidatesBuildsAria2ConfigAndRedactsSecrets()
    {
        const string secret = "P@ss:word/123!";
        var proxy = new WinPeProxyConfig
        {
            Enabled = true,
            Url = "http://proxy.local:8080",
            Username = "alice",
            Password = secret,
        };

        Assert.True(WinPeProxyConfigurator.Validate(proxy).IsSuccess);
        Assert.False(WinPeProxyConfigurator.Validate(new WinPeProxyConfig { Enabled = true, Url = "http://u:p@proxy:8080" }).IsSuccess);
        Assert.False(WinPeProxyConfigurator.Validate(new WinPeProxyConfig { Enabled = true, Url = "http://proxy:8080", Password = "line1\nline2" }).IsSuccess);

        var webProxy = WinPeProxyConfigurator.CreateWebProxy(proxy);
        Assert.True(webProxy.IsSuccess);
        Assert.NotNull(webProxy.Value);
        Assert.Null(webProxy.Value!.GetProxy(new Uri("http://localhost:5000/")));
        Assert.Null(webProxy.Value.GetProxy(new Uri("http://192.168.1.10/")));
        Assert.Equal(new Uri("http://proxy.local:8080/"), webProxy.Value.GetProxy(new Uri("https://download.microsoft.com/")));

        var conf = WinPeProxyConfigurator.BuildAria2ConfigFileContent(proxy);
        Assert.True(conf.IsSuccess);
        Assert.Contains("all-proxy=http://proxy.local:8080/", conf.Value, StringComparison.Ordinal);
        Assert.Contains("all-proxy-user=alice", conf.Value, StringComparison.Ordinal);
        Assert.Contains($"all-proxy-passwd={secret}", conf.Value, StringComparison.Ordinal);

        var sanitizedEnv = WinPeProxyConfigurator.BuildAria2SanitizedEnvironment();
        Assert.All(sanitizedEnv.Values, v => Assert.Equal(string.Empty, v));

        var escaped = Uri.EscapeDataString(secret);
        var scrubbed = WinPeProxyConfigurator.SanitizeText($"erro raw={secret} url=http://a:{escaped}@h", proxy);
        Assert.DoesNotContain(secret, scrubbed, StringComparison.Ordinal);
        Assert.DoesNotContain(escaped, scrubbed, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NetworkInitializerRunsDhcpDnsClockAndHttpsInOrder()
    {
        var steps = new List<string>();
        var dnsCalls = 0;
        var appliedProxy = false;
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero));
        var sntp = new FakeSntpClient((server, _) =>
        {
            steps.Add($"sntp:{server}");
            return OperationResults.Ok(clock.UtcNow.AddMinutes(1));
        });

        var runner = new FakeRunner(options =>
        {
            steps.Add("dhcp");
            Assert.EndsWith("wpeutil.exe", options.FileName, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(["InitializeNetwork"], options.Arguments);
            return new ProcessRunResult(0, string.Empty, string.Empty, false);
        });

        using var http = new HttpClient(new FakeHttpHandler(request =>
        {
            steps.Add($"https:{request.RequestUri!.Host}");
            var status = request.RequestUri.Host == "go.microsoft.com" ? HttpStatusCode.Forbidden : HttpStatusCode.OK;
            return Task.FromResult(new HttpResponseMessage(status));
        }));

        var clockSync = new SntpClockSync(clock, sntp, http);
        var initializer = new WinPeNetworkInitializer(
            runner,
            http,
            dnsResolver: (host, _) =>
            {
                dnsCalls++;
                steps.Add($"dns:{host}:{dnsCalls}");
                if (dnsCalls == 1)
                    throw new SocketException();
                return Task.FromResult<IPAddress[]>([IPAddress.Loopback]);
            },
            timeProvider: new FakeTimeProvider(clock.UtcNow),
            delayAsync: (_, _) => Task.CompletedTask,
            clockSync: clockSync,
            applyProxy: _ => appliedProxy = true);

        var config = new WinPeNetworkConfig
        {
            WaitTimeoutSeconds = 30,
            TestEndpoints = ["https://download.microsoft.com", "https://go.microsoft.com"],
            Proxy = new WinPeProxyConfig { Enabled = false },
            Ntp = new WinPeNtpConfig { Enabled = true, Servers = ["time.windows.com"], MaxDriftMinutes = 5, FallbackHttpDate = true },
        };

        var result = await initializer.InitializeAndVerifyAsync(config);

        Assert.True(result.IsSuccess, result.Message);
        Assert.True(appliedProxy);
        Assert.Equal(2, result.Value!.VerifiedEndpoints.Count);
        Assert.Equal(
            [
                "dhcp",
                "dns:download.microsoft.com:1",
                "dns:download.microsoft.com:2",
                "dns:go.microsoft.com:3",
                "sntp:time.windows.com",
                "https:download.microsoft.com",
                "https:go.microsoft.com",
            ],
            steps);
        Assert.False(result.Value.ClockSync!.Adjusted);
    }

    [Fact]
    public async Task NetworkInitializerFailsClearlyOnDhcpFailure()
    {
        var runner = new FakeRunner(_ => new ProcessRunResult(5, string.Empty, string.Empty, false));
        using var http = new HttpClient(new FakeHttpHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))));
        var initializer = new WinPeNetworkInitializer(runner, http, applyProxy: _ => { });

        var result = await initializer.InitializeAndVerifyAsync(new WinPeNetworkConfig { WaitTimeoutSeconds = 10 });

        Assert.Equal(OperationErrorCode.NetworkUnavailable, result.ErrorCode);
        Assert.Contains("DHCP", result.Message, StringComparison.Ordinal);
        Assert.Contains("Nenhuma alteração foi feita em disco", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NetworkInitializerTimesOutOnDnsAndHttps()
    {
        var timeDns = new FakeTimeProvider(new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero));
        var runner = new FakeRunner(_ => new ProcessRunResult(0, string.Empty, string.Empty, false));
        using var http = new HttpClient(new FakeHttpHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))));

        var dnsInit = new WinPeNetworkInitializer(
            runner,
            http,
            dnsResolver: (_, _) => throw new SocketException(),
            timeProvider: timeDns,
            delayAsync: (d, _) =>
            {
                timeDns.Advance(d);
                return Task.CompletedTask;
            },
            pollInterval: TimeSpan.FromSeconds(5),
            applyProxy: _ => { });

        var dnsResult = await dnsInit.InitializeAndVerifyAsync(new WinPeNetworkConfig
        {
            WaitTimeoutSeconds = 10,
            TestEndpoints = ["https://download.microsoft.com"],
        });

        Assert.Equal(OperationErrorCode.Timeout, dnsResult.ErrorCode);
        Assert.Contains("DNS", dnsResult.Message, StringComparison.Ordinal);
        Assert.Contains("Nenhuma alteração foi feita em disco", dnsResult.Message, StringComparison.Ordinal);

        var timeHttps = new FakeTimeProvider(new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero));
        using var failingHttp = new HttpClient(new FakeHttpHandler(_ => throw new HttpRequestException("TLS failed")));
        var httpsInit = new WinPeNetworkInitializer(
            runner,
            failingHttp,
            dnsResolver: (_, _) => Task.FromResult<IPAddress[]>([IPAddress.Loopback]),
            timeProvider: timeHttps,
            delayAsync: (d, _) =>
            {
                timeHttps.Advance(d);
                return Task.CompletedTask;
            },
            pollInterval: TimeSpan.FromSeconds(5),
            applyProxy: _ => { });

        var httpsResult = await httpsInit.InitializeAndVerifyAsync(new WinPeNetworkConfig
        {
            WaitTimeoutSeconds = 10,
            TestEndpoints = ["https://download.microsoft.com"],
        });

        Assert.Equal(OperationErrorCode.Timeout, httpsResult.ErrorCode);
        Assert.Contains("HTTPS", httpsResult.Message, StringComparison.Ordinal);
        Assert.Contains("Nenhuma alteração foi feita em disco", httpsResult.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NetworkInitializerFailsFastOnProxy407AndRejectsNonHttps()
    {
        var httpCalls = 0;
        var runner = new FakeRunner(_ => new ProcessRunResult(0, string.Empty, string.Empty, false));
        using var http = new HttpClient(new FakeHttpHandler(_ =>
        {
            httpCalls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ProxyAuthenticationRequired));
        }));

        var initializer = new WinPeNetworkInitializer(
            runner,
            http,
            dnsResolver: (_, _) => Task.FromResult<IPAddress[]>([IPAddress.Loopback]),
            applyProxy: _ => { });

        var authFail = await initializer.InitializeAndVerifyAsync(new WinPeNetworkConfig
        {
            WaitTimeoutSeconds = 30,
            TestEndpoints = ["https://download.microsoft.com"],
            Proxy = new WinPeProxyConfig { Enabled = true, Url = "http://proxy:8080", Username = "u", Password = "super-secret-value" },
        });

        Assert.Equal(OperationErrorCode.NetworkUnavailable, authFail.ErrorCode);
        Assert.Equal(1, httpCalls);
        Assert.Contains("407", authFail.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("super-secret-value", authFail.Message, StringComparison.Ordinal);

        var badEndpoint = await initializer.InitializeAndVerifyAsync(new WinPeNetworkConfig
        {
            WaitTimeoutSeconds = 30,
            TestEndpoints = ["http://download.microsoft.com"],
        });
        Assert.Equal(OperationErrorCode.InvalidArgument, badEndpoint.ErrorCode);
    }

    [Fact]
    public async Task NetworkInitializerLeavesDnsToTheProxy()
    {
        var runner = new FakeRunner(_ => new ProcessRunResult(0, string.Empty, string.Empty, false));
        using var http = new HttpClient(new FakeHttpHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))));
        var initializer = new WinPeNetworkInitializer(
            runner,
            http,
            dnsResolver: (_, _) => throw new System.Net.Sockets.SocketException(),
            applyProxy: _ => { });

        var result = await initializer.InitializeAndVerifyAsync(new WinPeNetworkConfig
        {
            Proxy = new WinPeProxyConfig { Enabled = true, Url = "http://proxy.local:8080" },
        });

        Assert.True(result.IsSuccess, result.Message);
    }

    [Fact]
    public async Task NetworkInitializerHonorsCancellation()
    {
        var runner = new FakeRunner(_ => new ProcessRunResult(0, string.Empty, string.Empty, false));
        using var http = new HttpClient(new FakeHttpHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))));
        var initializer = new WinPeNetworkInitializer(runner, http, applyProxy: _ => { });

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await initializer.InitializeAndVerifyAsync(
            new WinPeNetworkConfig { WaitTimeoutSeconds = 30 },
            cancellationToken: cts.Token);

        Assert.Equal(OperationErrorCode.Cancelled, result.ErrorCode);
    }

    [Fact]
    public void SntpPacketEncodingAndDecodingValidateHeaderAndTimestamp()
    {
        var request = UdpSntpClient.BuildSntpRequest();
        Assert.Equal(UdpSntpClient.PacketLength, request.Length);
        Assert.Equal(0x23, request[0]);

        var expectedUtc = new DateTimeOffset(2026, 12, 26, 15, 30, 45, TimeSpan.Zero);
        var response = BuildSntpServerPacket(expectedUtc, mode: 4, stratum: 2, leapIndicator: 0);

        var parsed = UdpSntpClient.ParseSntpResponse(response);
        Assert.True(parsed.IsSuccess, parsed.Message);
        Assert.Equal(expectedUtc, parsed.Value);

        Assert.False(UdpSntpClient.ParseSntpResponse(response.AsSpan(0, 10)).IsSuccess);
        Assert.False(UdpSntpClient.ParseSntpResponse(BuildSntpServerPacket(expectedUtc, mode: 3, stratum: 2, leapIndicator: 0)).IsSuccess);
        Assert.False(UdpSntpClient.ParseSntpResponse(BuildSntpServerPacket(expectedUtc, mode: 4, stratum: 0, leapIndicator: 0)).IsSuccess);
        Assert.False(UdpSntpClient.ParseSntpResponse(BuildSntpServerPacket(expectedUtc, mode: 4, stratum: 2, leapIndicator: 3)).IsSuccess);
    }

    [Fact]
    public async Task SntpClockSyncAdjustsOnlyWhenDriftExceedsMaxDriftMinutes()
    {
        var baseUtc = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var clockWithin = new FakeClock(baseUtc);
        var sntpWithin = new FakeSntpClient((_, _) => OperationResults.Ok(baseUtc.AddMinutes(5)));
        var syncWithin = new SntpClockSync(clockWithin, sntpWithin);

        var resultWithin = await syncWithin.SyncAsync(new WinPeNtpConfig { Enabled = true, Servers = ["ntp.test"], MaxDriftMinutes = 5 });
        Assert.True(resultWithin.IsSuccess, resultWithin.Message);
        Assert.False(resultWithin.Value!.Adjusted);
        Assert.Equal(0, clockWithin.SetCalls);

        var clockExceeded = new FakeClock(baseUtc);
        var targetUtc = baseUtc.AddMinutes(6);
        var sntpExceeded = new FakeSntpClient((_, _) => OperationResults.Ok(targetUtc));
        var syncExceeded = new SntpClockSync(clockExceeded, sntpExceeded);

        var resultExceeded = await syncExceeded.SyncAsync(new WinPeNtpConfig { Enabled = true, Servers = ["ntp.test"], MaxDriftMinutes = 5 });
        Assert.True(resultExceeded.IsSuccess, resultExceeded.Message);
        Assert.True(resultExceeded.Value!.Adjusted);
        Assert.Equal(1, clockExceeded.SetCalls);
        Assert.Equal(targetUtc, clockExceeded.UtcNow);
    }

    [Fact]
    public async Task SntpClockSyncFallsBackToHttpDateWhenEnabledAndSkipsWhenDisabled()
    {
        var localUtc = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var remoteUtc = new DateTimeOffset(2026, 12, 26, 16, 0, 0, TimeSpan.Zero);
        var clock = new FakeClock(localUtc);
        var sntp = new FakeSntpClient((_, _) => OperationResults.Fail<DateTimeOffset>(OperationErrorCode.NetworkUnavailable, "UDP 123 bloqueado"));
        var requestedSchemes = new List<string>();

        using var http = new HttpClient(new FakeHttpHandler(request =>
        {
            requestedSchemes.Add(request.RequestUri!.Scheme);
            if (request.RequestUri.Scheme == Uri.UriSchemeHttps)
                throw new HttpRequestException("Certificado ainda não válido");

            var response = new HttpResponseMessage(HttpStatusCode.OK);
            response.Headers.Date = remoteUtc;
            return Task.FromResult(response);
        }));

        var sync = new SntpClockSync(clock, sntp, http);
        var result = await sync.SyncAsync(
            new WinPeNtpConfig { Enabled = true, Servers = ["ntp.test"], MaxDriftMinutes = 5, FallbackHttpDate = true },
            ["https://download.microsoft.com"]);

        Assert.True(result.IsSuccess, result.Message);
        Assert.True(result.Value!.Adjusted);
        Assert.Equal(remoteUtc, clock.UtcNow);
        Assert.NotNull(result.Value.Warning);
        Assert.Equal(["https", "http"], requestedSchemes);

        var disabledClock = new FakeClock(localUtc);
        var disabledSync = new SntpClockSync(disabledClock, sntp, http);
        var disabledResult = await disabledSync.SyncAsync(
            new WinPeNtpConfig { Enabled = true, Servers = ["ntp.test"], MaxDriftMinutes = 5, FallbackHttpDate = false },
            ["https://download.microsoft.com"]);

        Assert.False(disabledResult.IsSuccess);
        Assert.Equal(0, disabledClock.SetCalls);
    }

    private static byte[] BuildSntpServerPacket(DateTimeOffset utc, int mode, byte stratum, int leapIndicator)
    {
        var packet = new byte[UdpSntpClient.PacketLength];
        packet[0] = (byte)((leapIndicator << 6) | (4 << 3) | mode);
        packet[1] = stratum;
        var ntpEpoch = new DateTimeOffset(1900, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var seconds = (uint)(utc - ntpEpoch).TotalSeconds;
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(40, 4), seconds);
        return packet;
    }

    private sealed class FakeClock(DateTimeOffset initialUtc) : IWinPeSystemClock
    {
        public DateTimeOffset UtcNow { get; private set; } = initialUtc;
        public int SetCalls { get; private set; }

        public OperationResult SetUtcNow(DateTimeOffset utcNow)
        {
            SetCalls++;
            UtcNow = utcNow;
            return OperationResult.Ok();
        }
    }

    private sealed class FakeSntpClient(Func<string, TimeSpan, OperationResult<DateTimeOffset>> handler) : ISntpClient
    {
        public Task<OperationResult<DateTimeOffset>> QueryUtcAsync(
            string server,
            TimeSpan timeout,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(handler(server, timeout));
    }

    private sealed class FakeRunner(Func<ProcessRunOptions, ProcessRunResult> handler) : IProcessRunner
    {
        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default) =>
            Task.FromResult(handler(options));
    }

    private sealed class FakeHttpHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request);
    }

    private sealed class FakeTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;
        public override long GetTimestamp() => _now.UtcTicks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }
}
