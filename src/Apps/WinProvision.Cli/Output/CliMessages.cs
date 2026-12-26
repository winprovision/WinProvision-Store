using WinProvision.Contracts.Operations;

namespace WinProvision.Cli.Output;

/// <summary>Motivo e ação sugerida em linguagem simples para um erro da CLI.</summary>
public sealed record ErrorAdvice(string Reason, string Action);

/// <summary>
/// Tradução central de provedores, erros, mensagens de operação e resumos para a saída humana da CLI.
/// Não altera o envelope JSON (que mantém os códigos e textos estáveis para automação).
/// </summary>
public static class CliMessages
{
    public const string LogsErrorHint = "winprovision logs tail --level error";

    private const string GenericFailureMessage = "Falha na operação.";

    public static string ProviderDisplayName(string? providerId) => providerId?.ToLowerInvariant() switch
    {
        "winget" => "WinGet",
        "msstore" => "Microsoft Store",
        "choco" or "chocolatey" => "Chocolatey",
        "winps" => "Windows PowerShell",
        "pwsh" => "PowerShell 7",
        "installer" => "Installer Packages",
        "catalog" or "winprovision-catalog" => "WinProvision Catalog",
        null or "" => "WinProvision",
        _ => providerId,
    };

    /// <summary>Conselho em linguagem simples para cada valor de <see cref="OperationErrorCode"/>.</summary>
    public static ErrorAdvice AdviceFor(OperationErrorCode code) => code switch
    {
        OperationErrorCode.None => new("A operação foi concluída sem erros.", "Nenhuma ação necessária."),
        OperationErrorCode.Unknown => new("Ocorreu uma falha inesperada.", "Tente novamente e, se persistir, consulte os logs."),
        OperationErrorCode.Cancelled => new("A operação foi cancelada.", "Execute o comando de novo quando quiser continuar."),
        OperationErrorCode.InvalidArgument => new("Os argumentos informados são inválidos.", "Confira a sintaxe com 'winprovision --help'."),
        OperationErrorCode.Timeout => new("O tempo limite foi excedido.", "Verifique a rede e tente novamente."),
        OperationErrorCode.ElevationRequired => new("Permissão de administrador necessária.", "Execute o terminal como Administrador e tente novamente."),
        OperationErrorCode.SessionNotInteractive => new("Esta operação precisa de uma sessão interativa.", "Execute o comando em um terminal interativo."),
        OperationErrorCode.ProcessLaunchFailed => new("Não foi possível iniciar o programa necessário.", "Execute 'winprovision doctor' para verificar os componentes."),
        OperationErrorCode.ProcessNonZeroExit => new("O programa externo encerrou com erro.", "Confira os detalhes nos logs e tente novamente."),
        OperationErrorCode.InstallerLocked => new("Outra instalação do Windows Installer está em andamento.", "Aguarde a instalação atual terminar e tente novamente."),
        OperationErrorCode.NetworkUnavailable => new("Sem conexão com a internet.", "Verifique a rede ou tente mais tarde."),
        OperationErrorCode.HashMismatch => new("A verificação de integridade do arquivo falhou.", "Tente baixar novamente; não use um arquivo corrompido."),
        OperationErrorCode.PackageNotFound => new("O pacote não foi encontrado.", "Confira o nome ou ID com 'winprovision search'."),
        OperationErrorCode.ProviderUnavailable => new("O gerenciador de pacotes não está disponível.", "Execute 'winprovision doctor' ou 'winprovision bootstrap'."),
        OperationErrorCode.CatalogError => new("Não foi possível ler o catálogo de pacotes.", "Verifique a rede ou execute 'winprovision doctor'."),
        OperationErrorCode.RegistryError => new("Não foi possível acessar o Registro do Windows.", "Verifique se você tem permissão e tente novamente."),
        OperationErrorCode.PurchaseRequired => new("Este aplicativo exige compra ou licença na Microsoft Store.", "Adquira o aplicativo na Microsoft Store antes de instalar."),
        OperationErrorCode.NotSupported => new("Esta operação não é suportada por este gerenciador.", "Use outro gerenciador com --source ou veja 'winprovision --help'."),
        _ => new("Ocorreu uma falha inesperada.", "Consulte os logs para mais detalhes."),
    };

    /// <summary>Tenta converter o texto de código de erro do envelope sem usar reflexão (NativeAOT).</summary>
    public static OperationErrorCode ParseErrorCode(string? errorCode) => errorCode switch
    {
        nameof(OperationErrorCode.None) => OperationErrorCode.None,
        nameof(OperationErrorCode.Cancelled) => OperationErrorCode.Cancelled,
        nameof(OperationErrorCode.InvalidArgument) => OperationErrorCode.InvalidArgument,
        nameof(OperationErrorCode.Timeout) => OperationErrorCode.Timeout,
        nameof(OperationErrorCode.ElevationRequired) => OperationErrorCode.ElevationRequired,
        nameof(OperationErrorCode.SessionNotInteractive) => OperationErrorCode.SessionNotInteractive,
        nameof(OperationErrorCode.ProcessLaunchFailed) => OperationErrorCode.ProcessLaunchFailed,
        nameof(OperationErrorCode.ProcessNonZeroExit) => OperationErrorCode.ProcessNonZeroExit,
        nameof(OperationErrorCode.InstallerLocked) => OperationErrorCode.InstallerLocked,
        nameof(OperationErrorCode.NetworkUnavailable) => OperationErrorCode.NetworkUnavailable,
        nameof(OperationErrorCode.HashMismatch) => OperationErrorCode.HashMismatch,
        nameof(OperationErrorCode.PackageNotFound) => OperationErrorCode.PackageNotFound,
        nameof(OperationErrorCode.ProviderUnavailable) => OperationErrorCode.ProviderUnavailable,
        nameof(OperationErrorCode.CatalogError) => OperationErrorCode.CatalogError,
        nameof(OperationErrorCode.RegistryError) => OperationErrorCode.RegistryError,
        nameof(OperationErrorCode.PurchaseRequired) => OperationErrorCode.PurchaseRequired,
        nameof(OperationErrorCode.NotSupported) => OperationErrorCode.NotSupported,
        _ => OperationErrorCode.Unknown,
    };

    /// <summary>Escreve uma falha ou aviso no formato padrão humano, sem expor códigos internos.</summary>
    public static void WriteFailure(CliWriter writer, CliFailure failure, bool isWarning)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(failure);

        var code = ParseErrorCode(failure.ErrorCode);
        // Falhas de comandos (não de um gerenciador) têm título e conselho próprios.
        var command = CommandFailure(failure);
        var advice = command?.Advice ?? AdviceFor(code);
        var subject = command?.Subject ?? FormatSubject(failure.Provider);
        var headline = isWarning
            ? $"{subject} retornou um aviso."
            : command is null && code == OperationErrorCode.InvalidArgument && IsRawValue(failure.Provider)
                ? $"Valor inválido: {failure.Provider}."
                : $"{subject} falhou.";

        var detail = CleanProviderMessage(failure.Message);
        var reason = !string.IsNullOrWhiteSpace(detail) && !IsGenericPlaceholder(detail)
            ? detail
            : advice.Reason;

        if (isWarning)
            writer.Warning(headline);
        else
            writer.Error(headline);

        writer.ErrorDetail("Motivo", EnsureSentence(reason));
        writer.ErrorDetail("O que fazer", advice.Action);
        if (!isWarning && command is null && code != OperationErrorCode.InvalidArgument && code != OperationErrorCode.Cancelled)
            writer.ErrorDetail("Detalhes", LogsErrorHint);
    }

    private static (string Subject, ErrorAdvice Advice)? CommandFailure(CliFailure failure) => failure.Provider switch
    {
        "app" => ("A consulta ao aplicativo", new(string.Empty, failure.ErrorCode == "disabled"
            ? "Ligue a API em segundo plano e reabra o aplicativo."
            : "Abra o WinProvision Store e tente novamente.")),
        "unattend" => ("O arquivo de resposta", new("Confira o arquivo e as opções informadas.", "Corrija o problema apontado e execute de novo.")),
        "profile" => ("O perfil", new("Não foi possível usar o perfil.", "Confira o caminho e o conteúdo do arquivo.")),
        _ => null,
    };

    /// <summary>Verdadeiro quando o sujeito é o próprio valor digitado (chave, caminho ou código), não um nome conhecido.</summary>
    private static bool IsRawValue(string provider) =>
        !string.IsNullOrWhiteSpace(provider) && (!provider.Contains('/', StringComparison.Ordinal) || provider.Contains('\\', StringComparison.Ordinal))
        && provider is not "cli" && ProviderDisplayName(provider) == provider;

    public static string JsonOperationMessage(string command, string subject, OperationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        return result.Status == OperationStatus.NeedsReboot
            ? $"{command} concluído: {subject}. Reinicialização necessária."
            : $"{command} concluído: {subject}.";
    }

    public static string HumanOperationMessage(string command, string subject, OperationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var phrase = command switch
        {
            "install" => $"O {subject} foi instalado.",
            "upgrade" => $"O {subject} foi atualizado.",
            "uninstall" => $"O {subject} foi desinstalado.",
            _ => $"{subject}: concluído.",
        };

        return result.Status == OperationStatus.NeedsReboot
            ? $"{phrase} Reinicialização necessária."
            : phrase;
    }

    public static string ListingSummary(int count) =>
        $"{Count(count, "pacote", "pacotes")}.";

    public static string OperationSummary(int succeeded, int failed, string singular, string plural)
    {
        if (failed == 0)
            return $"{Count(succeeded, singular, plural)}.";

        if (succeeded == 0)
            return $"{Count(failed, "falha", "falhas")}.";

        return $"{Count(succeeded, singular, plural)}, {Count(failed, "falha", "falhas")}.";
    }

    public static string Count(int quantity, string singular, string plural) =>
        $"{quantity} {(quantity == 1 ? singular : plural)}";

    public static string FormatSubject(string provider)
    {
        if (string.IsNullOrWhiteSpace(provider))
            return "A operação";

        var slash = provider.IndexOf('/', StringComparison.Ordinal);
        if (slash > 0 && slash < provider.Length - 1)
        {
            var providerId = provider[..slash];
            var itemId = provider[(slash + 1)..];
            return $"{itemId} ({ProviderDisplayName(providerId)})";
        }

        return provider is "cli" ? "A operação" : ProviderDisplayName(provider);
    }

    private static string CleanProviderMessage(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return string.Empty;

        return message.Trim();
    }

    private static bool IsGenericPlaceholder(string message) =>
        string.Equals(message, GenericFailureMessage, StringComparison.OrdinalIgnoreCase);

    private static string EnsureSentence(string text)
    {
        if (text.Length == 0)
            return text;

        var last = text[^1];
        return last is '.' or '!' or '?' ? text : $"{text}.";
    }
}
