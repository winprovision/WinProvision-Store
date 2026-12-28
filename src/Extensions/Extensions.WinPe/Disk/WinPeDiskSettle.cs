using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;

namespace WinProvision.Extensions.WinPe.Disk;

/// <summary>
/// Espera o Windows terminar de reconhecer partições e letras depois de uma alteração no disco. Os volumes montam de
/// forma assíncrona: uma única releitura imediata pode reprovar um disco que ficou correto.
/// </summary>
internal static class WinPeDiskSettle
{
    public const int MaxAttempts = 10;
    public static readonly TimeSpan DefaultDelay = TimeSpan.FromSeconds(1);

    /// <summary>Relê os discos até <paramref name="check"/> aprovar; esgotadas as tentativas, devolve a última falha.</summary>
    public static async Task<OperationResult<WinPeDiskProbeSnapshot>> WaitAsync(
        IWinPeDiskProbe probe,
        Func<WinPeDiskProbeSnapshot, OperationResult> check,
        TimeSpan delay,
        TimeProvider timeProvider)
    {
        for (var attempt = 1; ; attempt++)
        {
            var result = await probe.ProbeAsync(CancellationToken.None).ConfigureAwait(false);
            OperationResult failure;
            if (result.IsSuccess && result.Value is not null)
            {
                failure = check(result.Value);
                if (failure.IsSuccess)
                    return result;
            }
            else
            {
                failure = OperationResult.Fail(
                    result.ErrorCode == OperationErrorCode.None ? OperationErrorCode.Unknown : result.ErrorCode,
                    $"Falha ao reler os discos após a alteração: {result.Message}");
            }

            if (attempt >= MaxAttempts)
                return OperationResults.Fail<WinPeDiskProbeSnapshot>(failure.ErrorCode, failure.Message!);

            await Task.Delay(delay, timeProvider).ConfigureAwait(false);
        }
    }
}
