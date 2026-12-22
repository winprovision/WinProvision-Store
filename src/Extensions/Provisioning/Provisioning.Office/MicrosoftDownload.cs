using System.Buffers;
using WinProvision.Contracts.Operations;

namespace WinProvision.Providers.Provisioning.Office;

/// <summary>Download sem hash fixo aceito só quando termina em <c>https://download.microsoft.com</c>, com teto de tamanho.</summary>
internal static class MicrosoftDownload
{
    public const string Host = "download.microsoft.com";

    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(10);

    public static async Task<OperationResult> FetchAsync(
        Uri url, string destination, long maxBytes, string what,
        HttpMessageHandler? handler, CancellationToken cancellationToken)
    {
        using var http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        http.Timeout = System.Threading.Timeout.InfiniteTimeSpan;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            if (response.RequestMessage?.RequestUri is not { } final || final.Scheme != Uri.UriSchemeHttps
                || !final.Host.Equals(Host, StringComparison.OrdinalIgnoreCase))
                return OperationResult.Fail(OperationErrorCode.InvalidArgument, $"O download d{what} não terminou em https://{Host}.");
            if (!response.IsSuccessStatusCode)
                return OperationResult.Fail(OperationErrorCode.NetworkUnavailable, $"HTTP {(int)response.StatusCode} ao baixar {what}.");

            var tooBig = OperationResult.Fail(OperationErrorCode.InvalidArgument, $"O download d{what} excede o limite de tamanho.");
            if (response.Content.Headers.ContentLength > maxBytes)
                return tooBig;

            await using var source = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            await using var file = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None);
            var buffer = ArrayPool<byte>.Shared.Rent(81920);
            try
            {
                long total = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
                {
                    if ((total += read) > maxBytes)
                        return tooBig;
                    await file.WriteAsync(buffer.AsMemory(0, read), timeout.Token).ConfigureAwait(false);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            return OperationResult.Ok();
        }
        catch (HttpRequestException ex)
        {
            return OperationResult.Fail(OperationErrorCode.NetworkUnavailable, $"Falha de rede ao baixar {what}: {ex.Message}");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return OperationResult.Fail(OperationErrorCode.Timeout, $"O download d{what} excedeu o tempo limite.");
        }
    }
}
