// Papel equivalente à API em segundo plano do UniGetUI, reescrito: um pipe nomeado que só aceita o mesmo usuário e a mesma
// sessão do Windows, em vez de uma porta HTTP aberta a qualquer página do navegador.
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinProvision.Core.Ipc;

/// <summary>Atualização disponível informada pelo aplicativo aberto.</summary>
public sealed record AppUpdate(string Provider, string Id, string Name, string Version, string Available);

/// <summary>Resposta do aplicativo aberto. <paramref name="Error"/>: <c>disabled</c> (API desligada) ou <c>unknown</c>.</summary>
public sealed record AppReply(
    bool Ok,
    string? Error = null,
    string? Version = null,
    int? Operations = null,
    IReadOnlyList<AppUpdate>? Updates = null);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AppReply))]
internal sealed partial class AppChannelJsonContext : JsonSerializerContext;

/// <summary>
/// Conversa com o WinProvision Store aberto: uma linha de pedido, uma linha JSON de resposta.
/// <c>open &lt;link&gt;</c> vale sempre; <c>show</c>, <c>status</c> e <c>updates</c> dependem da opção "API em segundo plano".
/// </summary>
public static class AppChannel
{
    public const string Open = "open";
    public const string Show = "show";
    public const string Status = "status";
    public const string Updates = "updates";

    public const int MaxRequestBytes = 8192;
    private static readonly TimeSpan ExchangeTimeout = TimeSpan.FromSeconds(10);

    public static string DefaultPipeName { get; } = $"WinProvision.Store.{System.Diagnostics.Process.GetCurrentProcess().SessionId}";

    /// <summary>Atende um pedido por vez até <paramref name="cancellationToken"/>. Sai em silêncio se outra instância já atende.</summary>
    public static async Task ServeAsync(Func<string, string, Task<AppReply>> handle, string pipeName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    await AnswerAsync(pipe, handle, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidDataException)
                {
                    // Cliente que caiu, demorou ou mandou lixo não derruba o canal.
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                return;
            }
        }
    }

    private static async Task AnswerAsync(NamedPipeServerStream pipe, Func<string, string, Task<AppReply>> handle, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(ExchangeTimeout);
        var line = await ReadLineAsync(pipe, MaxRequestBytes, limit.Token).ConfigureAwait(false);
        var space = line.IndexOf(' ', StringComparison.Ordinal);
        var reply = space < 0
            ? await handle(line, "").ConfigureAwait(false)
            : await handle(line[..space], line[(space + 1)..]).ConfigureAwait(false);
        await pipe.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(reply, AppChannelJsonContext.Default.AppReply), limit.Token).ConfigureAwait(false);
        await pipe.WriteAsync("\n"u8.ToArray(), limit.Token).ConfigureAwait(false);
        // Fechar antes de o cliente ler perderia a resposta: espera ele desligar.
        _ = await pipe.ReadAsync(new byte[1], limit.Token).ConfigureAwait(false);
    }

    /// <summary>Envia um pedido; nulo quando o aplicativo não está aberto ou não pode ser alcançado (ex.: aberto como administrador).</summary>
    public static async Task<AppReply?> SendAsync(string command, string argument, string pipeName, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(ExchangeTimeout);
        try
        {
            await using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(400, limit.Token).ConfigureAwait(false);
            var line = argument.Length == 0 ? command : $"{command} {argument}";
            await pipe.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"), limit.Token).ConfigureAwait(false);
            var answer = await ReadLineAsync(pipe, 4 * 1024 * 1024, limit.Token).ConfigureAwait(false);
            return JsonSerializer.Deserialize(answer, AppChannelJsonContext.Default.AppReply);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or JsonException or InvalidDataException
            || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return null;
        }
    }

    private static async Task<string> ReadLineAsync(PipeStream pipe, int maxBytes, CancellationToken cancellationToken)
    {
        using var content = new MemoryStream();
        var buffer = new byte[4096];
        while (true)
        {
            var read = await pipe.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
                throw new InvalidDataException("Linha incompleta.");

            var end = Array.IndexOf(buffer, (byte)'\n', 0, read);
            content.Write(buffer, 0, end < 0 ? read : end);
            if (content.Length > maxBytes)
                throw new InvalidDataException("Linha longa demais.");
            if (end >= 0)
                return Encoding.UTF8.GetString(content.GetBuffer(), 0, (int)content.Length);
        }
    }
}
