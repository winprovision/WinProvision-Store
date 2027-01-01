using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;

namespace WinProvision.Core.Ipc;

/// <summary>
/// Andamento de <c>collection apply</c> para a janela. <paramref name="Kind"/>: <see cref="CollectionProgressChannel.Working"/>
/// (o que está em andamento, em <paramref name="Name"/>), <see cref="CollectionProgressChannel.Item"/> (resultado de um
/// item) ou <see cref="CollectionProgressChannel.Done"/>. <paramref name="Resume"/>: ainda haverá nova tentativa.
/// <paramref name="Group"/>: <c>preparation</c>, <c>settings</c> ou <c>programs</c>.
/// <paramref name="Warning"/>: o item terminou com aviso. <paramref name="WaitingForNetwork"/>: aguardando internet.
/// </summary>
/// <remarks>
/// A tela do primeiro logon (<see cref="CollectionProgressChannel.SetupArgument"/>) usa também: <c>plan</c> (itens previstos,
/// nome do perfil em <paramref name="Name"/>, log e os argumentos para repetir), <c>progress</c> (porcentagem),
/// <c>retry</c> (número da tentativa), <c>online</c> (a internet voltou) e <c>administrator</c> (conta comum;
/// <paramref name="Resume"/>: a retomada ficou registrada). A janela pequena ignora esses tipos.
/// </remarks>
public sealed record CollectionProgressMessage(
    string Kind, string? Key = null, string? Name = null, string? Status = null, string? Message = null, bool Resume = false, string? Group = null,
    bool? Warning = null, bool? WaitingForNetwork = null, IReadOnlyList<CollectionPlanItem>? Items = null, int? Attempt = null,
    int? Percentage = null, bool? Reboot = null, string? LogPath = null, IReadOnlyList<string>? Retry = null);

/// <summary>Um item previsto, para a tela saber o total antes de começar.</summary>
public sealed record CollectionPlanItem(string Key, string Name, string Group, string Provider, string Id, string? Version = null);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(CollectionProgressMessage))]
internal sealed partial class CollectionProgressJsonContext : JsonSerializerContext;

/// <summary>Uma linha JSON por mensagem, em pipe nomeado que só aceita o mesmo usuário.</summary>
public static class CollectionProgressChannel
{
    public const string Argument = "--collection-progress";
    /// <summary>Modo do aplicativo: tela cheia do primeiro logon e da retomada.</summary>
    public const string SetupArgument = "--setup-screen";
    public const string Plan = "plan";
    public const string Progress = "progress";
    public const string Retrying = "retry";
    public const string Online = "online";
    public const string Administrator = "administrator";
    public const string Working = "working";
    public const string Item = "item";
    public const string Done = "done";
    /// <summary>Chave de <see cref="Working"/>: o pacote offline está sendo conferido e os itens ainda não são conhecidos.</summary>
    public const string OfflineCheckKey = "check|offline";

    public static string NewPipeName() => $"WinProvision.Collection.{Guid.NewGuid():N}";

    /// <summary>Lado da janela: entrega cada mensagem até quem aplica encerrar o canal.</summary>
    public static async Task ReadAsync(string pipeName, Action<CollectionProgressMessage> handle, CancellationToken cancellationToken,
        TimeSpan? connectTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(handle);
        await using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.In, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync((int)(connectTimeout ?? TimeSpan.FromSeconds(10)).TotalMilliseconds, cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(pipe, Encoding.UTF8);
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (JsonSerializer.Deserialize(line, CollectionProgressJsonContext.Default.CollectionProgressMessage) is { } message)
                handle(message);
        }
    }

    internal static byte[] Line(CollectionProgressMessage message) =>
        [.. JsonSerializer.SerializeToUtf8Bytes(message, CollectionProgressJsonContext.Default.CollectionProgressMessage), (byte)'\n'];
}

/// <summary>
/// Lado de quem aplica. <see cref="Publish"/> nunca bloqueia: as mensagens esperam a janela conectar e, se ela for fechada,
/// são descartadas sem afetar a instalação.
/// </summary>
public sealed class CollectionProgressPublisher : IAsyncDisposable
{
    private static readonly TimeSpan DefaultFlushTimeout = TimeSpan.FromSeconds(20);
    private readonly TimeSpan _flushTimeout;

    private readonly Channel<CollectionProgressMessage> _queue = System.Threading.Channels.Channel.CreateUnbounded<CollectionProgressMessage>();
    private readonly CancellationTokenSource _stop = new();
    private readonly NamedPipeServerStream _pipe;
    private readonly Task _pump;

    /// <summary>Depois do descarte: a janela conectou e recebeu tudo.</summary>
    public bool Delivered { get; private set; }

    /// <param name="pipeName">Canal que a janela abre.</param>
    /// <param name="flushTimeout">Quanto o descarte espera a janela; o padrão são 20 segundos.</param>
    public CollectionProgressPublisher(string pipeName, TimeSpan? flushTimeout = null)
    {
        _flushTimeout = flushTimeout ?? DefaultFlushTimeout;
        _pipe = new NamedPipeServerStream(pipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        _pump = PumpAsync();
    }

    public void Publish(CollectionProgressMessage message) => _queue.Writer.TryWrite(message);

    private async Task PumpAsync()
    {
        try
        {
            await _pipe.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
            await foreach (var message in _queue.Reader.ReadAllAsync(_stop.Token).ConfigureAwait(false))
                await _pipe.WriteAsync(CollectionProgressChannel.Line(message), _stop.Token).ConfigureAwait(false);
            Delivered = true;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            // Janela fechada ou que nunca abriu: a aplicação segue.
        }
    }

    public async ValueTask DisposeAsync()
    {
        _queue.Writer.TryComplete();
        _stop.CancelAfter(_flushTimeout);
        await _pump.ConfigureAwait(false);
        await _pipe.DisposeAsync().ConfigureAwait(false);
        _stop.Dispose();
    }
}
