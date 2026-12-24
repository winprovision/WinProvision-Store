// Testes do enriquecimento sob demanda de host do instalador e tamanho do download (BLOCO-376).
using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Net.Http;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Gui.Shared.Models;
using Xunit;

namespace WinProvision.Gui.Tests;

public sealed class PackageMetadataEnricherTests
{
    private static PackageRow Row(string id, string provider = "winget", string? source = "winget") =>
        new(new PackageIdentity(provider, id, source), id, "1.0");

    private static PackageDetails DetailsWithUrl(PackageIdentity id, string? installerUrl) =>
        new(id, id.PackageId, "1.0") { InstallerUrl = installerUrl };

    [Theory]
    [InlineData(null, "")]
    [InlineData(0L, "")]
    [InlineData(-1024L, "")]
    [InlineData(512L, "512 B")]
    public void FormatBytes_ValoresBasicos(long? bytes, string expected) =>
        Assert.Equal(expected, PackageRow.FormatBytes(bytes));

    [Fact]
    public void FormatBytes_KbMbGb_UsaCulturaAtual()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            // WinProvision.Gui usa InvariantGlobalization=true; clonamos a cultura para validar o separador decimal.
            var commaCulture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            commaCulture.NumberFormat.NumberDecimalSeparator = ",";
            CultureInfo.CurrentCulture = commaCulture;
            Assert.Equal("12,4 KB", PackageRow.FormatBytes((long)Math.Round(12.4 * 1024)));
            Assert.Equal("12,4 MB", PackageRow.FormatBytes((long)Math.Round(12.4 * 1024 * 1024)));
            Assert.Equal("1,25 GB", PackageRow.FormatBytes((long)Math.Round(1.25 * 1024 * 1024 * 1024)));

            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            Assert.Equal("12.4 KB", PackageRow.FormatBytes((long)Math.Round(12.4 * 1024)));
            Assert.Equal("1.25 GB", PackageRow.FormatBytes((long)Math.Round(1.25 * 1024 * 1024 * 1024)));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void DownloadSizeSortKey_OrdenaNumericamenteSemValorPrimeiro()
    {
        var empty = Row("Empty");
        var small = Row("Small");
        small.DownloadSizeBytes = 1024;
        var big = Row("Big");
        big.DownloadSizeBytes = 2 * 1024 * 1024;

        var collection = new ObservablePackageCollection();
        collection.SortBy(ObservablePackageCollection.Sorter.DownloadSize);

        var ordered = collection.ApplyToList([new(big), new(small), new(empty)]);
        Assert.Equal(["Empty", "Small", "Big"], ordered.Select(w => w.Package.Id));
    }

    [Fact]
    public void Wrapper_NotificaHostETamanhoQuandoAtualizados()
    {
        var row = Row("App.One");
        var wrapper = new PackageWrapper(row);
        var changed = new List<string?>();
        ((INotifyPropertyChanged)wrapper).PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        row.InstallerHost = "cdn.example.com";
        row.DownloadSizeBytes = 2048;

        Assert.Contains(nameof(PackageWrapper.InstallerHostText), changed);
        Assert.Contains(nameof(PackageWrapper.InstallerHostTooltip), changed);
        Assert.Contains(nameof(PackageWrapper.DownloadSizeText), changed);
        Assert.Equal("cdn.example.com", wrapper.InstallerHostText);
        Assert.Equal("cdn.example.com", wrapper.InstallerHostTooltip);
        Assert.Equal(PackageRow.FormatBytes(2048), wrapper.DownloadSizeText);
    }

    [Theory]
    [InlineData("https://github.com/org/repo/releases/download/v1/app.exe", "github.com")]
    [InlineData("http://downloads.example.org/file.msi", "downloads.example.org")]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("nao-e-url", null)]
    [InlineData("file:///C:/temp/app.exe", null)]
    public void ExtractHost_FiltraEsquemasHttpHttps(string? url, string? expected) =>
        Assert.Equal(expected, PackageMetadataEnricher.ExtractHost(url));

    [Fact]
    public async Task EnrichAsync_ZeroChamadasQuandoAmbasColunasOcultas()
    {
        var enricher = new PackageMetadataEnricher();
        var detailsCalls = 0;
        var httpCalls = 0;
        using var http = new HttpClient(new FakeHeadHandler(_ =>
        {
            httpCalls++;
            return HeadResponse(1024);
        }));

        var row = Row("App.Hidden");
        await enricher.EnrichAsync(
            [row],
            needHost: false,
            needSize: false,
            (id, _) =>
            {
                detailsCalls++;
                return Task.FromResult(OperationResults.Ok(DetailsWithUrl(id, "https://cdn.example.com/a.exe")));
            },
            http,
            CancellationToken.None);

        Assert.Equal(0, detailsCalls);
        Assert.Equal(0, httpCalls);
        Assert.Equal(0, enricher.CacheCount);
        Assert.False(row.MetadataLoaded);
    }

    [Fact]
    public async Task EnrichAsync_ExtraiHostELeContentLengthViaHead()
    {
        var enricher = new PackageMetadataEnricher();
        HttpMethod? observedMethod = null;
        using var http = new HttpClient(new FakeHeadHandler(req =>
        {
            observedMethod = req.Method;
            return HeadResponse(5 * 1024 * 1024);
        }));

        var row = Row("App.One");
        await enricher.EnrichAsync(
            [row],
            needHost: true,
            needSize: true,
            (id, _) => Task.FromResult(OperationResults.Ok(DetailsWithUrl(id, "https://cdn.example.com/setup.exe"))),
            http,
            CancellationToken.None);

        Assert.Equal(HttpMethod.Head, observedMethod);
        Assert.Equal("cdn.example.com", row.InstallerHost);
        Assert.Equal(5L * 1024 * 1024, row.DownloadSizeBytes);
        Assert.True(row.MetadataLoaded);
        Assert.Equal(1, enricher.CacheCount);
    }

    [Fact]
    public async Task EnrichAsync_ReaproveitaCacheLruSemNovaRequisicao()
    {
        var enricher = new PackageMetadataEnricher();
        var detailsCalls = 0;
        var headCalls = 0;
        using var http = new HttpClient(new FakeHeadHandler(_ =>
        {
            Interlocked.Increment(ref headCalls);
            return HeadResponse(4096);
        }));

        Task<OperationResult<PackageDetails>> GetDetails(PackageIdentity id, CancellationToken _)
        {
            Interlocked.Increment(ref detailsCalls);
            return Task.FromResult(OperationResults.Ok(DetailsWithUrl(id, "https://cache.example.com/app.exe")));
        }

        var first = Row("App.Cached");
        await enricher.EnrichAsync([first], true, true, GetDetails, http, CancellationToken.None);
        Assert.Equal(1, detailsCalls);
        Assert.Equal(1, headCalls);

        var second = Row("App.Cached");
        await enricher.EnrichAsync([second], true, true, GetDetails, http, CancellationToken.None);
        Assert.Equal(1, detailsCalls);
        Assert.Equal(1, headCalls);
        Assert.Equal("cache.example.com", second.InstallerHost);
        Assert.Equal(4096, second.DownloadSizeBytes);
        Assert.True(second.MetadataLoaded);
    }

    [Fact]
    public async Task EnrichAsync_RespeitaTetoLruDe256Entradas()
    {
        var enricher = new PackageMetadataEnricher();
        using var http = new HttpClient(new FakeHeadHandler(_ => HeadResponse(1024)));
        var rows = Enumerable.Range(0, 300).Select(i => Row($"App.{i}")).ToList();

        await enricher.EnrichAsync(
            rows,
            needHost: true,
            needSize: true,
            (id, _) => Task.FromResult(OperationResults.Ok(DetailsWithUrl(id, $"https://cdn.example.com/{id.PackageId}.exe"))),
            http,
            CancellationToken.None,
            maxBatch: 300);

        Assert.Equal(PackageMetadataEnricher.DefaultCacheCapacity, enricher.CacheCount);
    }

    [Fact]
    public async Task EnrichAsync_RespeitaCancelamentoENaoPropagaExcecaoHttp()
    {
        var enricher = new PackageMetadataEnricher();
        using var http = new HttpClient(new FakeHeadHandler(_ => throw new HttpRequestException("falha simulada")));

        var row = Row("App.HttpFail");
        await enricher.EnrichAsync(
            [row],
            needHost: true,
            needSize: true,
            (id, _) => Task.FromResult(OperationResults.Ok(DetailsWithUrl(id, "https://fail.example.com/app.exe"))),
            http,
            CancellationToken.None);

        Assert.Equal("fail.example.com", row.InstallerHost);
        Assert.Null(row.DownloadSizeBytes);
        Assert.True(row.MetadataLoaded);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var callsAfterCancel = 0;
        var cancelledRow = Row("App.Cancelled");
        await enricher.EnrichAsync(
            [cancelledRow],
            needHost: true,
            needSize: true,
            (id, _) =>
            {
                callsAfterCancel++;
                return Task.FromResult(OperationResults.Ok(DetailsWithUrl(id, "https://never.example.com/app.exe")));
            },
            http,
            cts.Token);

        Assert.Equal(0, callsAfterCancel);
        Assert.Null(cancelledRow.InstallerHost);
    }

    [Fact]
    public async Task EnrichAsync_PreencheADataENaoRepeteOQueOProvedorNaoInforma()
    {
        var enricher = new PackageMetadataEnricher();
        var calls = 0;
        Task<OperationResult<PackageDetails>> GetDetails(PackageIdentity id, CancellationToken _)
        {
            calls++;
            return Task.FromResult(id.PackageId switch
            {
                "App.Dated" => OperationResults.Ok(new PackageDetails(id, id.PackageId, "1.0") { ReleaseDate = "2026-01-02" }),
                "App.Silent" => OperationResults.Ok(DetailsWithUrl(id, null)),
                _ => OperationResults.Fail<PackageDetails>(OperationErrorCode.NetworkUnavailable, "falha simulada"),
            });
        }

        var rows = new[] { Row("App.Dated"), Row("App.Silent"), Row("App.Fails") };
        for (var i = 0; i < 2; i++)
            await enricher.EnrichAsync(rows, false, false, GetDetails, null, CancellationToken.None, needDate: true);

        Assert.Equal(PackageRow.ParseReleaseDate("2026-01-02"), rows[0].ReleaseDate);
        Assert.Null(rows[1].ReleaseDate);
        Assert.Equal(3, calls);

        // Lista recarregada: só a que falhou é consultada de novo.
        await enricher.EnrichAsync([Row("App.Silent"), Row("App.Fails")], false, false, GetDetails, null, CancellationToken.None, needDate: true);
        Assert.Equal(4, calls);
    }

    private static HttpResponseMessage HeadResponse(long contentLength)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([]),
        };
        response.Content.Headers.ContentLength = contentLength;
        return response;
    }

    private sealed class FakeHeadHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
