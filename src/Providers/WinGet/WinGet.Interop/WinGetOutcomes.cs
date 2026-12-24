using WinProvision.Contracts.Operations;

namespace WinProvision.Providers.WinGet.Interop;

/// <summary>Códigos de saída do WinGet e dos instaladores que têm significado próprio; usado pela CLI e pela API COM.</summary>
public static class WinGetOutcomes
{
    /// <summary>0x8A150056: o instalador não aceita rodar como administrador.</summary>
    public const int ElevationProhibited = unchecked((int)0x8A150056);

    /// <summary>Nulo quando o código não tem tratamento próprio.</summary>
    public static OperationResult? TryMap(int code, string packageId) => unchecked((uint)code) switch
    {
        3010 or 1641 or 0x8A150109 or 0x8A15010B =>
            OperationResult.RebootRequired($"Concluído: {packageId}. Reinicialização necessária."),
        1602 or 1223 or 0x8A150005 or 0x8A150077 or 0x8A15010C =>
            OperationResult.CancelledResult($"Operação cancelada para '{packageId}'."),
        0x8A15004F or 0x8A15010E => OperationResult.Ok($"'{packageId}' já está nesta versão ou em uma mais nova."),
        0x8A15010D => OperationResult.Ok($"'{packageId}' já está instalado."),
        1618 => OperationResult.Fail(OperationErrorCode.InstallerLocked,
            $"Outra instalação está em andamento (1618). Aguarde e tente '{packageId}' de novo.", code),
        0x80073D28 => OperationResult.ElevationRequired($"'{packageId}' exige privilégios de administrador."),
        0x8A150010 => Failure($"Não há instalador compatível com este computador para '{packageId}'.", code),
        0x8A150011 => Failure($"A verificação de segurança de '{packageId}' falhou (hash diferente). O instalador não foi executado.", code),
        0x8A150056 => Failure($"O instalador de '{packageId}' não permite execução como administrador.", code),
        0x8A150105 => Failure($"Não há espaço em disco suficiente para '{packageId}'.", code),
        0x8A150108 => Failure($"O instalador de '{packageId}' falhou; procure o suporte do fabricante.", code),
        0x8A150114 => Failure($"'{packageId}' não pode ser atualizado pelo WinGet; atualize pelo próprio programa.", code),
        _ => null
    };

    private static OperationResult Failure(string message, int code) =>
        OperationResult.Fail(OperationErrorCode.ProcessNonZeroExit, message, code);
}
