using System.Buffers.Binary;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;

namespace WinProvision.Extensions.WinPe.Network;

/// <summary>Implementação Win32 de leitura e ajuste do relógio UTC (<c>SetSystemTime</c>, NativeAOT).</summary>
public sealed partial class WindowsWinPeSystemClock : IWinPeSystemClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;

    public OperationResult SetUtcNow(DateTimeOffset utcNow)
    {
        var utc = utcNow.UtcDateTime;
        var st = new SystemTime(
            Year: (ushort)utc.Year,
            Month: (ushort)utc.Month,
            DayOfWeek: (ushort)utc.DayOfWeek,
            Day: (ushort)utc.Day,
            Hour: (ushort)utc.Hour,
            Minute: (ushort)utc.Minute,
            Second: (ushort)utc.Second,
            Milliseconds: (ushort)utc.Millisecond);

        if (!SetSystemTime(in st))
        {
            var error = Marshal.GetLastPInvokeError();
            return OperationResult.Fail(
                OperationErrorCode.Unknown,
                $"Não foi possível ajustar o relógio do sistema (Win32 {error}).");
        }

        return OperationResult.Ok($"Relógio ajustado para {utc:O}.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct SystemTime(
        ushort Year,
        ushort Month,
        ushort DayOfWeek,
        ushort Day,
        ushort Hour,
        ushort Minute,
        ushort Second,
        ushort Milliseconds);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetSystemTime(in SystemTime lpSystemTime);
}

/// <summary>Cliente SNTPv4 (RFC 4330) mínimo sobre UDP 123.</summary>
public sealed class UdpSntpClient : ISntpClient
{
    public const int NtpPort = 123;
    public const int PacketLength = 48;

    private static readonly DateTimeOffset NtpEpoch = new(1900, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public async Task<OperationResult<DateTimeOffset>> QueryUtcAsync(
        string server,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(server))
            return OperationResults.Fail<DateTimeOffset>(OperationErrorCode.InvalidArgument, "Servidor NTP vazio.");

        if (timeout <= TimeSpan.Zero)
            return OperationResults.Fail<DateTimeOffset>(OperationErrorCode.Timeout, "Tempo limite esgotado antes da consulta SNTP.");

        using var udp = new UdpClient();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        try
        {
            var request = BuildSntpRequest();
            await udp.SendAsync(request, server.Trim(), NtpPort, timeoutCts.Token).ConfigureAwait(false);
            var receive = await udp.ReceiveAsync(timeoutCts.Token).ConfigureAwait(false);
            return ParseSntpResponse(receive.Buffer);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return OperationResults.Cancelled<DateTimeOffset>("Consulta SNTP cancelada.");
        }
        catch (OperationCanceledException)
        {
            return OperationResults.Fail<DateTimeOffset>(
                OperationErrorCode.Timeout,
                $"Tempo limite ao consultar o servidor SNTP '{server}'.");
        }
        catch (SocketException ex)
        {
            return OperationResults.Fail<DateTimeOffset>(
                OperationErrorCode.NetworkUnavailable,
                $"Falha SNTP em '{server}': {ex.Message}");
        }
    }

    internal static byte[] BuildSntpRequest()
    {
        var packet = new byte[PacketLength];
        // LI=0 (sem aviso), VN=4 (NTPv4), Mode=3 (cliente).
        packet[0] = 0x23;
        // Nonce aleatório no campo Transmit Timestamp (bytes 40..47) conforme RFC 4330.
        RandomNumberGenerator.Fill(packet.AsSpan(40, 8));
        return packet;
    }

    internal static OperationResult<DateTimeOffset> ParseSntpResponse(ReadOnlySpan<byte> response)
    {
        if (response.Length < PacketLength)
        {
            return OperationResults.Fail<DateTimeOffset>(
                OperationErrorCode.NetworkUnavailable,
                $"Resposta SNTP truncada ({response.Length} bytes).");
        }

        var leapIndicator = (response[0] >> 6) & 0x03;
        var mode = response[0] & 0x07;
        var stratum = response[1];

        if (mode is not (4 or 5))
        {
            return OperationResults.Fail<DateTimeOffset>(
                OperationErrorCode.NetworkUnavailable,
                $"Modo SNTP inesperado na resposta: {mode}.");
        }

        if (leapIndicator == 3 || stratum is 0 or > 15)
        {
            return OperationResults.Fail<DateTimeOffset>(
                OperationErrorCode.NetworkUnavailable,
                $"Servidor SNTP não sincronizado (stratum={stratum}, LI={leapIndicator}).");
        }

        var integerSeconds = BinaryPrimitives.ReadUInt32BigEndian(response.Slice(40, 4));
        var fraction = BinaryPrimitives.ReadUInt32BigEndian(response.Slice(44, 4));

        if (integerSeconds == 0)
        {
            return OperationResults.Fail<DateTimeOffset>(
                OperationErrorCode.NetworkUnavailable,
                "Resposta SNTP com timestamp zerado.");
        }

        var milliseconds = (long)(((ulong)fraction * 1000UL) >> 32);
        var utc = NtpEpoch.AddSeconds(integerSeconds).AddMilliseconds(milliseconds);
        return OperationResults.Ok(utc);
    }
}

/// <summary>
/// Sincroniza o relógio UTC antes das validações TLS usando SNTP (UDP 123),
/// com fallback opcional pelo cabeçalho HTTP <c>Date</c> (registrando aviso por não ser autenticado).
/// Só altera o relógio quando o desvio ultrapassa <c>maxDriftMinutes</c>.
/// </summary>
public sealed class SntpClockSync
{
    private static readonly TimeSpan DefaultPerServerTimeout = TimeSpan.FromSeconds(5);

    private readonly IWinPeSystemClock _clock;
    private readonly ISntpClient _sntpClient;
    private readonly HttpClient? _httpClient;
    private readonly TimeSpan _perServerTimeout;
    private readonly WinPeProxyConfig? _proxy;

    public SntpClockSync(
        IWinPeSystemClock clock,
        ISntpClient sntpClient,
        HttpClient? httpClient = null,
        TimeSpan? perServerTimeout = null,
        WinPeProxyConfig? proxy = null)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _sntpClient = sntpClient ?? throw new ArgumentNullException(nameof(sntpClient));
        _httpClient = httpClient;
        _perServerTimeout = perServerTimeout is { } t && t > TimeSpan.Zero ? t : DefaultPerServerTimeout;
        _proxy = proxy;
    }

    public async Task<OperationResult<WinPeClockSyncResult>> SyncAsync(
        WinPeNtpConfig config,
        IReadOnlyList<string>? fallbackHttpEndpoints = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);

        var localBefore = _clock.UtcNow;
        if (!config.Enabled)
        {
            return OperationResults.Ok(new WinPeClockSyncResult(
                Adjusted: false,
                Source: null,
                Drift: TimeSpan.Zero,
                UtcBefore: localBefore,
                UtcAfter: localBefore));
        }

        if (config.MaxDriftMinutes < 1)
        {
            return OperationResults.Fail<WinPeClockSyncResult>(
                OperationErrorCode.InvalidArgument,
                "O desvio máximo de relógio (maxDriftMinutes) deve ser maior ou igual a 1.");
        }

        DateTimeOffset? remoteUtc = null;
        string? source = null;
        string? warning = null;
        var failures = new List<string>();

        if (config.Servers is not null)
        {
            foreach (var rawServer in config.Servers)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var server = rawServer?.Trim();
                if (string.IsNullOrEmpty(server))
                    continue;

                var query = await _sntpClient.QueryUtcAsync(server, _perServerTimeout, cancellationToken).ConfigureAwait(false);
                if (query.IsSuccess && query.Value != default)
                {
                    remoteUtc = query.Value.ToUniversalTime();
                    source = $"SNTP ({server})";
                    break;
                }

                if (query.ErrorCode == OperationErrorCode.Cancelled || cancellationToken.IsCancellationRequested)
                    return OperationResults.Cancelled<WinPeClockSyncResult>("Sincronização de relógio cancelada.");

                failures.Add($"{server}: {query.Message}");
            }
        }

        if (remoteUtc is null && config.FallbackHttpDate && _httpClient is not null && fallbackHttpEndpoints is { Count: > 0 })
        {
            var httpDate = await TryReadHttpDateAsync(fallbackHttpEndpoints, cancellationToken).ConfigureAwait(false);
            if (httpDate is not null)
            {
                remoteUtc = httpDate.Value.Utc;
                source = $"HTTP Date ({httpDate.Value.Endpoint})";
                warning = "O SNTP (UDP 123) não respondeu; horário obtido pelo cabeçalho HTTP Date (não autenticado).";
            }
            else
            {
                failures.Add("HTTP Date indisponível");
            }
        }

        if (remoteUtc is null)
        {
            var details = failures.Count > 0 ? string.Join("; ", failures) : "nenhum servidor configurado";
            return OperationResults.Fail<WinPeClockSyncResult>(
                OperationErrorCode.NetworkUnavailable,
                $"Não foi possível obter a hora de referência ({WinPeProxyConfigurator.SanitizeText(details, _proxy)}).");
        }

        var localNow = _clock.UtcNow;
        var drift = remoteUtc.Value - localNow;
        var maxDrift = TimeSpan.FromMinutes(config.MaxDriftMinutes);

        if (drift.Duration() <= maxDrift)
        {
            return OperationResults.Ok(new WinPeClockSyncResult(
                Adjusted: false,
                Source: source,
                Drift: drift,
                UtcBefore: localNow,
                UtcAfter: localNow,
                Warning: warning));
        }

        var setResult = _clock.SetUtcNow(remoteUtc.Value);
        if (!setResult.IsSuccess)
        {
            return OperationResults.Fail<WinPeClockSyncResult>(
                setResult.ErrorCode,
                setResult.Message ?? "Falha ao ajustar o relógio do sistema.");
        }

        return OperationResults.Ok(new WinPeClockSyncResult(
            Adjusted: true,
            Source: source,
            Drift: drift,
            UtcBefore: localNow,
            UtcAfter: remoteUtc.Value,
            Warning: warning));
    }

    private async Task<(DateTimeOffset Utc, string Endpoint)?> TryReadHttpDateAsync(
        IReadOnlyList<string> endpoints,
        CancellationToken cancellationToken)
    {
        foreach (var raw in endpoints)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri))
                continue;

            var direct = await ProbeDateHeaderAsync(uri, cancellationToken).ConfigureAwait(false);
            if (direct is not null)
                return (direct.Value, uri.Host);

            // Se o relógio estiver muito errado (ex.: 2020), a validação TLS recusa HTTPS;
            // tentar HTTP no mesmo host serve apenas para recuperar o cabeçalho Date com aviso.
            if (uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                var plainHttp = new UriBuilder(uri) { Scheme = Uri.UriSchemeHttp, Port = -1 }.Uri;
                var fallback = await ProbeDateHeaderAsync(plainHttp, cancellationToken).ConfigureAwait(false);
                if (fallback is not null)
                    return (fallback.Value, plainHttp.Host);
            }
        }

        return null;
    }

    private async Task<DateTimeOffset?> ProbeDateHeaderAsync(Uri uri, CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_perServerTimeout);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, uri);
            using var response = await _httpClient!.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeoutCts.Token).ConfigureAwait(false);

            if (response.Headers.Date is { } date && date.Year is >= 2020 and <= 2100)
                return date.ToUniversalTime();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            // Tenta o próximo endpoint ou esquema.
        }

        return null;
    }
}
