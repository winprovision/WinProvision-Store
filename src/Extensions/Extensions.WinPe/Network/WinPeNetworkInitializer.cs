using System.Globalization;
using System.Net;
using System.Net.Sockets;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Process;

namespace WinProvision.Extensions.WinPe.Network;

/// <summary>
/// Verifica e inicializa a rede do WinPE antes de qualquer alteração em disco:
/// valida/aplica proxy, aguarda DHCP via <c>wpeutil InitializeNetwork</c>, resolve DNS,
/// opcionalmente sincroniza o relógio (SNTP + fallback HTTP Date) e testa HTTPS nos endpoints da configuração.
/// </summary>
public sealed class WinPeNetworkInitializer
{
    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan HttpAttemptTimeout = TimeSpan.FromSeconds(20);
    private readonly IProcessRunner _runner;
    private readonly HttpClient _http;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _dnsResolver;
    private readonly TimeProvider _timeProvider;
    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
    private readonly TimeSpan _pollInterval;
    private readonly SntpClockSync? _clockSync;
    private readonly Action<WinPeProxyConfig?> _applyProxy;
    private readonly string _wpeutilPath;

    public WinPeNetworkInitializer(
        IProcessRunner runner,
        HttpClient http,
        Func<string, CancellationToken, Task<IPAddress[]>>? dnsResolver = null,
        TimeProvider? timeProvider = null,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null,
        TimeSpan? pollInterval = null,
        SntpClockSync? clockSync = null,
        Action<WinPeProxyConfig?>? applyProxy = null,
        string? wpeutilPath = null)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _dnsResolver = dnsResolver ?? ((host, ct) => Dns.GetHostAddressesAsync(host, ct));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _delayAsync = delayAsync ?? ((delay, ct) => Task.Delay(delay, _timeProvider, ct));
        _pollInterval = pollInterval is { } interval && interval > TimeSpan.Zero ? interval : DefaultPollInterval;
        _clockSync = clockSync;
        _applyProxy = applyProxy ?? (proxy => WinPeProxyConfigurator.ApplyGlobal(proxy));
        _wpeutilPath = string.IsNullOrWhiteSpace(wpeutilPath)
            ? Path.Combine(Environment.SystemDirectory, "wpeutil.exe")
            : wpeutilPath;
    }

    public async Task<OperationResult<WinPeNetworkCheckResult>> InitializeAndVerifyAsync(
        WinPeNetworkConfig config,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);

        if (config.WaitTimeoutSeconds <= 0)
        {
            return Fail(
                OperationErrorCode.InvalidArgument,
                "O tempo limite de rede (waitTimeoutSeconds) deve ser maior que zero. Nenhuma alteração foi feita em disco.");
        }

        if (config.TestEndpoints is null || config.TestEndpoints.Count == 0)
        {
            return Fail(
                OperationErrorCode.InvalidArgument,
                "Nenhum endpoint HTTPS foi informado em 'network.testEndpoints'. Nenhuma alteração foi feita em disco.");
        }

        var endpoints = new List<Uri>(config.TestEndpoints.Count);
        foreach (var raw in config.TestEndpoints)
        {
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)
                || !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                return Fail(
                    OperationErrorCode.InvalidArgument,
                    $"Endpoint de verificação de rede inválido (exige https://): '{raw}'. Nenhuma alteração foi feita em disco.");
            }

            endpoints.Add(uri);
        }

        // 1. Validar e aplicar proxy antes de qualquer tentativa de rede (nunca logar senha).
        var proxyValidation = WinPeProxyConfigurator.Validate(config.Proxy);
        if (!proxyValidation.IsSuccess)
        {
            return Fail(
                proxyValidation.ErrorCode,
                $"{proxyValidation.Message} Nenhuma alteração foi feita em disco.");
        }

        var warnings = new List<string>();
        var startedAt = _timeProvider.GetTimestamp();
        var totalTimeout = TimeSpan.FromSeconds(config.WaitTimeoutSeconds);

        try
        {
            _applyProxy(config.Proxy);

            // 2. Inicializar rede e aguardar DHCP (wpeutil InitializeNetwork sem /NoWait).
            progress?.Report(new OperationProgress("network.dhcp", null, "Inicializando rede e aguardando DHCP..."));
            var dhcpRemaining = Remaining(startedAt, totalTimeout);
            if (dhcpRemaining <= TimeSpan.Zero)
                return FailTimeout("DHCP", "tempo limite esgotado antes de iniciar a rede");

            var dhcpRun = await _runner.RunAsync(
                new ProcessRunOptions(
                    _wpeutilPath,
                    ["InitializeNetwork"],
                    Timeout: dhcpRemaining,
                    CloseStandardInput: true),
                cancellationToken).ConfigureAwait(false);

            if (cancellationToken.IsCancellationRequested)
                return OperationResults.Cancelled<WinPeNetworkCheckResult>("Verificação de rede cancelada. Nenhuma alteração foi feita em disco.");

            if (dhcpRun.TimedOut)
                return FailTimeout("DHCP", "wpeutil.exe InitializeNetwork excedeu o tempo limite");

            if (dhcpRun.ExitCode != 0)
            {
                return Fail(
                    OperationErrorCode.NetworkUnavailable,
                    $"Falha ao inicializar a rede (DHCP) via wpeutil.exe (código {dhcpRun.ExitCode}). Nenhuma alteração foi feita em disco.",
                    dhcpRun.ExitCode);
            }

            // 3. Aguardar resolução DNS para todos os hosts distintos.
            // Com proxy, quem resolve os nomes é ele; o DNS local pode não conhecê-los.
            var hosts = config.Proxy is { Enabled: true }
                ? []
                : endpoints.Select(u => u.Host).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            progress?.Report(new OperationProgress("network.dns", null, "Verificando resolução DNS..."));
            var dnsResult = await WaitForDnsAsync(hosts, startedAt, totalTimeout, config.Proxy, cancellationToken).ConfigureAwait(false);
            if (!dnsResult.IsSuccess)
                return Fail(dnsResult.ErrorCode, dnsResult.Message!);

            // 4. Sincronizar relógio (opcional) antes da validação TLS/HTTPS.
            WinPeClockSyncResult? clockResult = null;
            if (config.Ntp is { Enabled: true } && _clockSync is not null)
            {
                var clockRemaining = Remaining(startedAt, totalTimeout);
                if (clockRemaining <= TimeSpan.Zero)
                    return FailTimeout("relógio", "tempo limite esgotado antes da sincronização do relógio");

                progress?.Report(new OperationProgress("network.clock", null, "Verificando relógio do sistema..."));
                using var clockTimeoutCts = new CancellationTokenSource(clockRemaining, _timeProvider);
                using var clockCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, clockTimeoutCts.Token);

                try
                {
                    var sync = await _clockSync.SyncAsync(config.Ntp, config.TestEndpoints, clockCts.Token).ConfigureAwait(false);
                    if (cancellationToken.IsCancellationRequested)
                        return OperationResults.Cancelled<WinPeNetworkCheckResult>("Verificação de rede cancelada. Nenhuma alteração foi feita em disco.");

                    if (sync.IsSuccess && sync.Value is not null)
                    {
                        clockResult = sync.Value;
                        if (!string.IsNullOrWhiteSpace(sync.Value.Warning))
                            warnings.Add(sync.Value.Warning);
                    }
                    else
                    {
                        warnings.Add($"Aviso ao sincronizar relógio: {WinPeProxyConfigurator.SanitizeText(sync.Message, config.Proxy)}");
                    }
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    warnings.Add("Aviso ao sincronizar relógio: tempo limite esgotado.");
                }
            }

            // 5. Verificar conectividade HTTPS em cada endpoint configurado.
            progress?.Report(new OperationProgress("network.https", null, "Verificando acesso HTTPS aos endpoints configurados..."));
            var httpsResult = await WaitForHttpsAsync(endpoints, startedAt, totalTimeout, config.Proxy, progress, cancellationToken).ConfigureAwait(false);
            if (!httpsResult.IsSuccess)
                return Fail(httpsResult.ErrorCode, httpsResult.Message!);

            var elapsed = _timeProvider.GetElapsedTime(startedAt);
            progress?.Report(new OperationProgress("network.ready", 100, "Rede verificada com sucesso."));

            return OperationResults.Ok(new WinPeNetworkCheckResult(
                VerifiedEndpoints: [.. endpoints.Select(u => u.AbsoluteUri)],
                Elapsed: elapsed,
                ClockSync: clockResult,
                Warnings: warnings));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return OperationResults.Cancelled<WinPeNetworkCheckResult>("Verificação de rede cancelada. Nenhuma alteração foi feita em disco.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            return Fail(
                OperationErrorCode.NetworkUnavailable,
                $"Falha inesperada na verificação de rede: {WinPeProxyConfigurator.SanitizeText(ex.Message, config.Proxy)}. Nenhuma alteração foi feita em disco.");
        }
    }

    private async Task<OperationResult> WaitForDnsAsync(
        IReadOnlyList<string> hosts,
        long startedAt,
        TimeSpan totalTimeout,
        WinPeProxyConfig? proxy,
        CancellationToken cancellationToken)
    {
        foreach (var host in hosts)
        {
            string? lastError = null;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var remaining = Remaining(startedAt, totalTimeout);
                if (remaining <= TimeSpan.Zero)
                {
                    var detail = string.IsNullOrWhiteSpace(lastError) ? "sem resposta" : lastError;
                    return OperationResult.Fail(
                        OperationErrorCode.Timeout,
                        $"Tempo limite esgotado na resolução DNS de '{host}' ({detail}). Nenhuma alteração foi feita em disco.");
                }

                try
                {
                    using var timeoutCts = new CancellationTokenSource(remaining, _timeProvider);
                    using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

                    var addresses = await _dnsResolver(host, attemptCts.Token).ConfigureAwait(false);
                    if (addresses is { Length: > 0 })
                        break;

                    lastError = "nenhum endereço retornado";
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException)
                {
                    return OperationResult.Fail(
                        OperationErrorCode.Timeout,
                        $"Tempo limite esgotado na resolução DNS de '{host}'. Nenhuma alteração foi feita em disco.");
                }
                catch (Exception ex) when (ex is SocketException or ArgumentException)
                {
                    lastError = WinPeProxyConfigurator.SanitizeText(ex.Message, proxy);
                }

                await DelayBoundedAsync(startedAt, totalTimeout, cancellationToken).ConfigureAwait(false);
            }
        }

        return OperationResult.Ok();
    }

    private async Task<OperationResult> WaitForHttpsAsync(
        IReadOnlyList<Uri> endpoints,
        long startedAt,
        TimeSpan totalTimeout,
        WinPeProxyConfig? proxy,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        foreach (var endpoint in endpoints)
        {
            string? lastError = null;
            var endpointStartedAt = _timeProvider.GetTimestamp();
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var remaining = Remaining(startedAt, totalTimeout);
                if (remaining <= TimeSpan.Zero)
                {
                    var detail = string.IsNullOrWhiteSpace(lastError) ? "sem resposta" : lastError;
                    return OperationResult.Fail(
                        OperationErrorCode.Timeout,
                        $"Tempo limite esgotado no teste HTTPS de '{endpoint.AbsoluteUri}' ({detail}). Nenhuma alteração foi feita em disco.");
                }

                try
                {
                    // Uma conexão travada não pode consumir todo o prazo: corta a tentativa e tenta de novo.
                    var attempt = remaining < HttpAttemptTimeout ? remaining : HttpAttemptTimeout;
                    using var timeoutCts = new CancellationTokenSource(attempt, _timeProvider);
                    using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

                    using var request = new HttpRequestMessage(HttpMethod.Head, endpoint);
                    using var response = await _http.SendAsync(
                        request,
                        HttpCompletionOption.ResponseHeadersRead,
                        attemptCts.Token).ConfigureAwait(false);

                    var code = (int)response.StatusCode;
                    if (response.StatusCode == HttpStatusCode.ProxyAuthenticationRequired)
                    {
                        return OperationResult.Fail(
                            OperationErrorCode.NetworkUnavailable,
                            $"O proxy recusou autenticação (HTTP 407) ao testar '{endpoint.AbsoluteUri}'. Nenhuma alteração foi feita em disco.");
                    }

                    // Endpoints raiz da Microsoft (ex.: download.microsoft.com) podem responder 403/404 após handshake TLS válido.
                    if (code < 500)
                    {
                        // A duração fica no registro: é o que mostra onde a verificação demora.
                        var seconds = _timeProvider.GetElapsedTime(endpointStartedAt).TotalSeconds;
                        progress?.Report(new OperationProgress(
                            "network.https", null, string.Create(CultureInfo.InvariantCulture, $"{endpoint.Host} respondeu em {seconds:0} s.")));
                        break;
                    }

                    lastError = $"HTTP {code}";
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException)
                {
                    lastError = "o servidor não respondeu a tempo";
                }
                catch (HttpRequestException ex)
                {
                    lastError = WinPeProxyConfigurator.SanitizeText(ex.Message, proxy);
                }

                progress?.Report(new OperationProgress("network.https", null, $"{endpoint.Host}: {lastError}. Nova tentativa..."));
                await DelayBoundedAsync(startedAt, totalTimeout, cancellationToken).ConfigureAwait(false);
            }
        }

        return OperationResult.Ok();
    }

    private async Task DelayBoundedAsync(long startedAt, TimeSpan totalTimeout, CancellationToken cancellationToken)
    {
        var remaining = Remaining(startedAt, totalTimeout);
        if (remaining <= TimeSpan.Zero)
            return;

        var wait = remaining < _pollInterval ? remaining : _pollInterval;
        await _delayAsync(wait, cancellationToken).ConfigureAwait(false);
    }

    private TimeSpan Remaining(long startedAt, TimeSpan totalTimeout) =>
        totalTimeout - _timeProvider.GetElapsedTime(startedAt);

    private static OperationResult<WinPeNetworkCheckResult> FailTimeout(string stage, string reason) =>
        Fail(
            OperationErrorCode.Timeout,
            $"Tempo limite esgotado na etapa de {stage} ({reason}). Nenhuma alteração foi feita em disco.");

    private static OperationResult<WinPeNetworkCheckResult> Fail(
        OperationErrorCode code,
        string message,
        int? exitCode = null) =>
        OperationResults.Fail<WinPeNetworkCheckResult>(code, message, exitCode);
}
