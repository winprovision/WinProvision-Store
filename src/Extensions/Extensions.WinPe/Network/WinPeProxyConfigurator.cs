using System.Net;
using System.Net.Sockets;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Settings;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Diagnostics;
using WinProvision.Core.Network;

namespace WinProvision.Extensions.WinPe.Network;

/// <summary>
/// Valida e aplica a configuração de proxy do WinPE sem expor senhas em linha de comando,
/// variáveis de ambiente herdadas por subprocessos ou mensagens de log.
/// </summary>
public static class WinPeProxyConfigurator
{
    private static readonly string[] ProxyEnvironmentVariables =
    [
        "HTTP_PROXY",
        "HTTPS_PROXY",
        "ALL_PROXY",
        "http_proxy",
        "https_proxy",
        "all_proxy",
    ];

    /// <summary>Valida URL e campos de credencial (sem caracteres de controle nem UserInfo embutido).</summary>
    public static OperationResult<Uri?> Validate(WinPeProxyConfig? proxy)
    {
        if (proxy is null || !proxy.Enabled)
            return OperationResults.Ok<Uri?>(null);

        if (!ProxyRuntime.IsValidProxyUrl(proxy.Url, out var uri) || uri is null)
        {
            return OperationResults.Fail<Uri?>(
                OperationErrorCode.InvalidArgument,
                "A URL do proxy é inválida. Use http://, https://, socks4:// ou socks5:// sem credenciais embutidas.");
        }

        if (HasControlOrLineBreak(proxy.Url)
            || HasControlOrLineBreak(proxy.Username)
            || HasControlOrLineBreak(proxy.Password))
        {
            return OperationResults.Fail<Uri?>(
                OperationErrorCode.InvalidArgument,
                "A configuração de proxy contém caracteres de controle ou quebras de linha não permitidos.");
        }

        return OperationResults.Ok<Uri?>(uri);
    }

    /// <summary>Aplica o proxy no <see cref="ProxyRuntime"/> global do processo.</summary>
    public static OperationResult ApplyGlobal(WinPeProxyConfig? proxy)
    {
        var validated = Validate(proxy);
        if (!validated.IsSuccess)
            return OperationResult.Fail(validated.ErrorCode, validated.Message!);

        if (proxy is null || !proxy.Enabled)
        {
            ProxyRuntime.Apply(new ProxySettings { Enabled = false }, null);
            return OperationResult.Ok("Proxy desativado.");
        }

        var hasAuth = !string.IsNullOrEmpty(proxy.Username) && !string.IsNullOrEmpty(proxy.Password);
        var settings = new ProxySettings
        {
            Enabled = true,
            Url = validated.Value!.AbsoluteUri,
            AuthEnabled = hasAuth,
            Username = hasAuth ? proxy.Username : null,
        };

        ProxyRuntime.Apply(settings, hasAuth ? proxy.Password : null);
        return OperationResult.Ok($"Proxy configurado para {validated.Value.Authority}.");
    }

    /// <summary>Cria um <see cref="IWebProxy"/> isolado (sem alterar o estado global do processo).</summary>
    public static OperationResult<IWebProxy?> CreateWebProxy(WinPeProxyConfig? proxy)
    {
        var validated = Validate(proxy);
        if (!validated.IsSuccess)
            return OperationResults.Fail<IWebProxy?>(validated.ErrorCode, validated.Message!);

        if (proxy is null || !proxy.Enabled || validated.Value is not { } uri)
            return OperationResults.Ok<IWebProxy?>(null);

        var hasAuth = !string.IsNullOrEmpty(proxy.Username) && !string.IsNullOrEmpty(proxy.Password);
        var credentials = hasAuth ? new NetworkCredential(proxy.Username, proxy.Password) : null;
        IWebProxy webProxy = new IsolatedWinPeProxy(uri, credentials);
        return OperationResults.Ok<IWebProxy?>(webProxy);
    }

    /// <summary>
    /// Gera o conteúdo do arquivo temporário <c>--conf-path</c> do <c>aria2c</c> para que
    /// usuário e senha nunca apareçam na linha de comando nem nos logs.
    /// </summary>
    public static OperationResult<string?> BuildAria2ConfigFileContent(WinPeProxyConfig? proxy)
    {
        var validated = Validate(proxy);
        if (!validated.IsSuccess)
            return OperationResults.Fail<string?>(validated.ErrorCode, validated.Message!);

        if (proxy is null || !proxy.Enabled || validated.Value is not { } uri)
            return OperationResults.Ok<string?>(null);

        var lines = new List<string>(3)
        {
            $"all-proxy={uri.AbsoluteUri}",
        };

        if (!string.IsNullOrEmpty(proxy.Username))
            lines.Add($"all-proxy-user={proxy.Username}");

        if (!string.IsNullOrEmpty(proxy.Password))
            lines.Add($"all-proxy-passwd={proxy.Password}");

        return OperationResults.Ok<string?>(string.Join('\n', lines) + '\n');
    }

    /// <summary>
    /// Limpa variáveis de ambiente de proxy ao invocar o <c>aria2c</c> com <c>--conf-path</c>,
    /// evitando que credenciais herdadas de <see cref="ProxyRuntime"/> cheguem ao ambiente do processo filho.
    /// </summary>
    public static IReadOnlyDictionary<string, string> BuildAria2SanitizedEnvironment()
    {
        var env = new Dictionary<string, string>(ProxyEnvironmentVariables.Length, StringComparer.Ordinal);
        foreach (var name in ProxyEnvironmentVariables)
            env[name] = string.Empty;

        return env;
    }

    /// <summary>Redige credenciais conhecidas do proxy além da sanitização padrão de <see cref="LogSanitizer"/>.</summary>
    public static string SanitizeText(string? text, WinPeProxyConfig? proxy)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        var result = LogSanitizer.Sanitize(text);
        if (proxy is not null && !string.IsNullOrEmpty(proxy.Password))
        {
            result = result.Replace(proxy.Password, LogSanitizer.Redacted, StringComparison.Ordinal);

            var escaped = Uri.EscapeDataString(proxy.Password);
            if (escaped.Length > 0)
                result = result.Replace(escaped, LogSanitizer.Redacted, StringComparison.OrdinalIgnoreCase);
        }

        return result;
    }

    private static bool HasControlOrLineBreak(string? value) =>
        value is not null && value.Any(c => char.IsControl(c) || c is '\r' or '\n');

    private sealed class IsolatedWinPeProxy(Uri proxyUri, NetworkCredential? credentials) : IWebProxy
    {
        public ICredentials? Credentials
        {
            get => credentials;
            set => throw new NotSupportedException("As credenciais do proxy WinPE são imutáveis.");
        }

        public Uri? GetProxy(Uri destination) =>
            IsBypassed(destination) ? null : proxyUri;

        public bool IsBypassed(Uri host)
        {
            if (host.IsLoopback)
                return true;

            if (IPAddress.TryParse(host.Host, out var address))
            {
                if (IPAddress.IsLoopback(address))
                    return true;

                if (address.AddressFamily == AddressFamily.InterNetwork)
                {
                    var bytes = address.GetAddressBytes();
                    return bytes[0] == 10
                        || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
                        || (bytes[0] == 192 && bytes[1] == 168)
                        || (bytes[0] == 169 && bytes[1] == 254);
                }
            }

            return !host.Host.Contains('.', StringComparison.Ordinal);
        }
    }
}
