using WinProvision.Contracts.Operations;

namespace WinProvision.Cli.Output;

/// <summary>Códigos de saída padronizados (docs/uso/cli/referencia-cli.md, "Códigos de saída").</summary>
public static class ExitCodes
{
    /// <summary>Sucesso total, ou pacote já instalado/atualizado (idempotente).</summary>
    public const int Success = 0;

    /// <summary>Falha operacional em pacote ou tarefa.</summary>
    public const int Failure = 1;

    /// <summary>Erro de sintaxe, argumento inválido ou perfil malformado.</summary>
    public const int Usage = 2;

    /// <summary>Sucesso, porém reinicialização necessária (<c>ERROR_SUCCESS_REBOOT_REQUIRED</c>).</summary>
    public const int RebootRequired = 3010;

    /// <summary>Aplicação parcial de um perfil: nada falhou, mas há itens pulados ou com aviso (<c>apply</c>).</summary>
    public const int Partial = 4;

    /// <summary>Permissão insuficiente (<c>ERROR_ACCESS_DENIED</c>).</summary>
    public const int AccessDenied = 5;

    /// <summary>Operação cancelada pelo usuário (Ctrl+C).</summary>
    public const int Cancelled = 130;

    /// <summary>Converte o resultado de um módulo ou provedor no código de saída da CLI.</summary>
    public static int From(OperationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        return result.Status switch
        {
            OperationStatus.Success or OperationStatus.PartialSuccess => Success,
            OperationStatus.NeedsReboot => RebootRequired,
            OperationStatus.RequiresElevation => AccessDenied,
            OperationStatus.Cancelled => Cancelled,
            _ => result.ErrorCode switch
            {
                OperationErrorCode.ElevationRequired => AccessDenied,
                OperationErrorCode.InvalidArgument => Usage,
                OperationErrorCode.Cancelled => Cancelled,
                _ => Failure,
            },
        };
    }

    /// <summary>
    /// Combina dois códigos de várias operações. Falhas e cancelamentos prevalecem sobre reinicialização, e esta sobre sucesso.
    /// </summary>
    public static int Combine(int current, int next) => Rank(next) > Rank(current) ? next : current;

    private static int Rank(int code) => code switch
    {
        Success => 0,
        Partial => 1,
        RebootRequired => 2,
        Failure => 3,
        Usage => 4,
        AccessDenied => 5,
        Cancelled => 6,
        _ => 3,
    };
}
