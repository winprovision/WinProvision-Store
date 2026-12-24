#if DEBUG
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using WinProvision.Contracts.Download;
using WinProvision.Contracts.Execution;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Providers.WinProvisionCatalog.Catalog;
using WinProvision.Providers.WinProvisionCatalog.Installer;
using WinProvision.Providers.WinProvisionCatalog.Orchestrator;
using Xunit;

namespace WinProvision.Providers.Tests;

public sealed class CatalogV3EndToEndTests : IDisposable
{
    private const string ExpectedFakeInstallerUrl = "https://example.invalid/e2e/fake-setup.exe";
    private const string ExpectedFakeInstallerSha256 = "52471f40844c527801dfd15941fc1919ff8bc2b0d1e11551ae8bc557ea75ae53";
    private static readonly byte[] FakeInstallerBytes = Encoding.ASCII.GetBytes("fake-installer-e2e");

    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "wp-catalog-e2e-" + Guid.NewGuid().ToString("N"));

    private static string FixtureCatalogRoot => Path.Combine(
        AppContext.BaseDirectory,
        "Fixtures",
        "CatalogV3E2E");

    private static string TestPublicKeyPath => Path.Combine(
        AppContext.BaseDirectory,
        "Fixtures",
        "CatalogV3",
        "keys",
        "test-only-public.pem");

    public CatalogV3EndToEndTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task ExampleE2eInnoInSetupCompleteInstallsViaCatalogAndValidatesRustSignature()
    {
        Assert.Equal(ExpectedFakeInstallerSha256, Convert.ToHexStringLower(SHA256.HashData(FakeInstallerBytes)));

        using var server = new LoopbackCatalogServer(FixtureCatalogRoot);
        var cacheDir = Path.Combine(_tempRoot, "cache-happy");
        var downloadDir = Path.Combine(_tempRoot, "dl-happy");
        Directory.CreateDirectory(cacheDir);
        Directory.CreateDirectory(downloadDir);

        var downloadRequests = new List<DownloadRequest>();
        var processRunner = new FakeProcessRunner(_ => new ProcessRunResult(0, "ok", "", false));
        var downloadService = new RecordingDownloadService(req =>
        {
            downloadRequests.Add(req);
            Directory.CreateDirectory(Path.GetDirectoryName(req.DestinationPath)!);
            File.WriteAllBytes(req.DestinationPath, FakeInstallerBytes);
            return OperationResult.Ok(req.DestinationPath);
        });

        using var client = CreateLoopbackClient(server.BaseUrl, cacheDir);
        var orchestrator = CreateOrchestrator(client, downloadService, processRunner);

        var result = await orchestrator.TryInstallAsync(
            new CatalogApplyRequest("Example.E2eInno", Phase: ExecutionPhase.SetupComplete)
            {
                SystemArchitecture = "x64",
                DownloadDirectory = downloadDir
            });

        Assert.Equal(CatalogApplyOutcome.Installed, result.Outcome);
        Assert.True(result.OperationResult.IsSuccess, result.Reason);

        var downloadReq = Assert.Single(downloadRequests);
        Assert.Equal(new Uri(ExpectedFakeInstallerUrl), downloadReq.Source);
        Assert.Equal(ExpectedFakeInstallerSha256, downloadReq.ExpectedSha256);

        var runCall = Assert.Single(processRunner.Calls);
        Assert.Equal(downloadReq.DestinationPath, runCall.FileName);
        Assert.Equal(["/SP-", "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART"], runCall.Arguments);

        var status = client.GetCachedStatus();
        Assert.True(status.HasCachedRoot);
        Assert.True(status.IsSignatureValid);
        Assert.Equal(1, status.AcceptedSequence);
        Assert.Equal(1, status.CachedRootSequence);
    }

    [Fact]
    public async Task ExampleE2eExeNoSwitchInSetupCompleteReturnsFallbackWithoutRunningProcess()
    {
        using var server = new LoopbackCatalogServer(FixtureCatalogRoot);
        var cacheDir = Path.Combine(_tempRoot, "cache-noswitch");
        var downloadDir = Path.Combine(_tempRoot, "dl-noswitch");
        Directory.CreateDirectory(cacheDir);
        Directory.CreateDirectory(downloadDir);

        var downloadCalled = false;
        var processRunner = new FakeProcessRunner(_ => new ProcessRunResult(0, "", "", false));
        var downloadService = new RecordingDownloadService(_ =>
        {
            downloadCalled = true;
            return OperationResult.Ok();
        });

        using var client = CreateLoopbackClient(server.BaseUrl, cacheDir);
        var orchestrator = CreateOrchestrator(client, downloadService, processRunner);

        var result = await orchestrator.TryInstallAsync(
            new CatalogApplyRequest("Example.E2eExeNoSwitch", Phase: ExecutionPhase.SetupComplete)
            {
                SystemArchitecture = "x64",
                DownloadDirectory = downloadDir
            });

        Assert.Equal(CatalogApplyOutcome.FallbackAllowed, result.Outcome);
        Assert.Contains("silent switches", result.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.False(downloadCalled);
        Assert.Empty(processRunner.Calls);
    }

    [Fact]
    public async Task TamperedDownloadBytesReturnFallbackHashMismatchAndNeverRunProcess()
    {
        using var server = new LoopbackCatalogServer(FixtureCatalogRoot);
        var cacheDir = Path.Combine(_tempRoot, "cache-badhash");
        var downloadDir = Path.Combine(_tempRoot, "dl-badhash");
        Directory.CreateDirectory(cacheDir);
        Directory.CreateDirectory(downloadDir);

        var processRunner = new FakeProcessRunner(_ => new ProcessRunResult(0, "", "", false));
        var downloadService = new RecordingDownloadService(req =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(req.DestinationPath)!);
            File.WriteAllBytes(req.DestinationPath, Encoding.ASCII.GetBytes("tampered-installer-bytes"));
            return OperationResult.Ok(req.DestinationPath);
        });

        using var client = CreateLoopbackClient(server.BaseUrl, cacheDir);
        var orchestrator = CreateOrchestrator(client, downloadService, processRunner);

        var result = await orchestrator.TryInstallAsync(
            new CatalogApplyRequest("Example.E2eInno", Phase: ExecutionPhase.SetupComplete)
            {
                SystemArchitecture = "x64",
                DownloadDirectory = downloadDir
            });

        Assert.Equal(CatalogApplyOutcome.FallbackAllowed, result.Outcome);
        Assert.Equal(OperationErrorCode.HashMismatch, result.OperationResult.ErrorCode);
        Assert.Empty(processRunner.Calls);
    }

    [Fact]
    public async Task TamperedRootJsonReturnsFallbackInvalidSignatureAndNeverRunsProcess()
    {
        using var server = new LoopbackCatalogServer(
            FixtureCatalogRoot,
            relativePath =>
            {
                if (!string.Equals(relativePath, "root.json", StringComparison.Ordinal))
                    return null;

                var original = File.ReadAllBytes(Path.Combine(FixtureCatalogRoot, "root.json"));
                // Altera 1 byte dentro do campo upstreamCommit preservando JSON válido, mas invalidando a assinatura.
                var marker = Encoding.ASCII.GetBytes("upstreamCommit");
                var idx = original.AsSpan().IndexOf(marker);
                Assert.True(idx >= 0);
                var valueOffset = idx + marker.Length + 4;
                original[valueOffset] = original[valueOffset] == (byte)'0' ? (byte)'1' : (byte)'0';
                return original;
            });

        var cacheDir = Path.Combine(_tempRoot, "cache-badsig");
        var downloadDir = Path.Combine(_tempRoot, "dl-badsig");
        Directory.CreateDirectory(cacheDir);
        Directory.CreateDirectory(downloadDir);

        var downloadCalled = false;
        var processRunner = new FakeProcessRunner(_ => new ProcessRunResult(0, "", "", false));
        var downloadService = new RecordingDownloadService(_ =>
        {
            downloadCalled = true;
            return OperationResult.Ok();
        });

        using var client = CreateLoopbackClient(server.BaseUrl, cacheDir);
        var orchestrator = CreateOrchestrator(client, downloadService, processRunner);

        var result = await orchestrator.TryInstallAsync(
            new CatalogApplyRequest("Example.E2eInno", Phase: ExecutionPhase.SetupComplete)
            {
                SystemArchitecture = "x64",
                DownloadDirectory = downloadDir
            });

        Assert.Equal(CatalogApplyOutcome.FallbackAllowed, result.Outcome);
        Assert.Equal(OperationErrorCode.CatalogError, result.OperationResult.ErrorCode);
        Assert.Contains("Assinatura", result.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.False(downloadCalled);
        Assert.Empty(processRunner.Calls);
        Assert.False(client.GetCachedStatus().HasCachedRoot);
    }

    private static CatalogClient CreateLoopbackClient(Uri baseUrl, string cacheDir)
    {
        var publicPem = File.ReadAllText(TestPublicKeyPath);
        return new CatalogClient(new CatalogClientOptions
        {
            BaseUrl = baseUrl,
            CacheDirectory = cacheDir,
            DevelopmentPublicKeyPem = publicPem,
            AllowDevelopmentLoopbackHttp = true
        });
    }

    private static CatalogOrchestrator CreateOrchestrator(
        CatalogClient client,
        IDownloadService downloadService,
        IProcessRunner processRunner)
    {
        var installer = new CatalogPackageInstaller(
            downloadService,
            processRunner,
            new PassThroughElevationService(),
            new AlwaysInstalledVerifier());

        return new CatalogOrchestrator(
            client,
            installer,
            new FakeExecutionEnvironment(PrivilegeLevel.System),
            () => ["en-US"]);
    }

    private sealed class RecordingDownloadService(Func<DownloadRequest, OperationResult> handler) : IDownloadService
    {
        public Task<OperationResult> DownloadAsync(
            DownloadRequest request,
            IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(handler(request));
    }

    private sealed class PassThroughElevationService : IElevationService
    {
        public Task<OperationResult<ElevatedCommand>> PrepareAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok(new ElevatedCommand(fileName, arguments)));
    }

    private sealed class AlwaysInstalledVerifier : IInstalledProductVerifier
    {
        public bool IsInstalled(string? productCode, string? upgradeCode, string? displayName, PackageScope scope) => true;
    }

    /// <summary>
    /// Servidor HTTP/1.1 mínimo em loopback (<see cref="IPAddress.Loopback"/>, porta efêmera) servindo somente
    /// a pasta configurada, sem depender de reserva de URL no Windows.
    /// </summary>
    private sealed class LoopbackCatalogServer : IDisposable
    {
        private readonly string _rootFullPath;
        private readonly Func<string, byte[]?>? _overrideResponder;
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptTask;

        public Uri BaseUrl { get; }

        public LoopbackCatalogServer(string rootDir, Func<string, byte[]?>? overrideResponder = null)
        {
            _rootFullPath = Path.GetFullPath(rootDir);
            if (!_rootFullPath.EndsWith(Path.DirectorySeparatorChar))
                _rootFullPath += Path.DirectorySeparatorChar;

            _overrideResponder = overrideResponder;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();

            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            BaseUrl = new Uri($"http://127.0.0.1:{port}/", UriKind.Absolute);
            _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
        }

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (SocketException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
        }

        private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
        {
            using (client)
            {
                await using var stream = client.GetStream();
                var buffer = new byte[8192];
                var totalRead = 0;

                while (totalRead < buffer.Length)
                {
                    var read = await stream.ReadAsync(buffer.AsMemory(totalRead), ct).ConfigureAwait(false);
                    if (read == 0)
                        break;

                    totalRead += read;
                    if (buffer.AsSpan(0, totalRead).IndexOf("\r\n\r\n"u8) >= 0)
                        break;
                }

                var requestText = Encoding.ASCII.GetString(buffer, 0, totalRead);
                var firstLineEnd = requestText.IndexOf("\r\n", StringComparison.Ordinal);
                var requestLine = firstLineEnd >= 0 ? requestText[..firstLineEnd] : requestText;
                var parts = requestLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);

                if (parts.Length < 2 || !string.Equals(parts[0], "GET", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteResponseAsync(stream, "405 Method Not Allowed", [], ct).ConfigureAwait(false);
                    return;
                }

                var rawTarget = parts[1];
                var queryIdx = rawTarget.IndexOf('?');
                if (queryIdx >= 0)
                    rawTarget = rawTarget[..queryIdx];

                var relativePath = rawTarget.TrimStart('/');
                if (!CatalogPathValidator.IsSafeRelativePath(relativePath))
                {
                    await WriteResponseAsync(stream, "403 Forbidden", [], ct).ConfigureAwait(false);
                    return;
                }

                var overridden = _overrideResponder?.Invoke(relativePath);
                if (overridden is not null)
                {
                    await WriteResponseAsync(stream, "200 OK", overridden, ct).ConfigureAwait(false);
                    return;
                }

                var candidatePath = Path.GetFullPath(Path.Combine(_rootFullPath, relativePath.Replace('/', Path.DirectorySeparatorChar)));
                if (!candidatePath.StartsWith(_rootFullPath, StringComparison.OrdinalIgnoreCase) || !File.Exists(candidatePath))
                {
                    await WriteResponseAsync(stream, "404 Not Found", [], ct).ConfigureAwait(false);
                    return;
                }

                var body = await File.ReadAllBytesAsync(candidatePath, ct).ConfigureAwait(false);
                await WriteResponseAsync(stream, "200 OK", body, ct).ConfigureAwait(false);
            }
        }

        private static async Task WriteResponseAsync(NetworkStream stream, string status, byte[] body, CancellationToken ct)
        {
            var header = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 {status}\r\nContent-Length: {body.Length}\r\nContent-Type: application/octet-stream\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(header, ct).ConfigureAwait(false);
            if (body.Length > 0)
                await stream.WriteAsync(body, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            try
            {
                _acceptTask.GetAwaiter().GetResult();
            }
            catch (Exception)
            {
            }
            _cts.Dispose();
        }
    }
}
#endif
