using System.Security;
using Microsoft.Win32;
using WinProvision.Contracts.Operations;
using WinProvision.Core.Storage;

namespace WinProvision.Providers.Provisioning.Profile;

internal static class RegistryWrites
{
    public const RegistryHive Hive = RegistryHive.CurrentUser;

    /// <summary>Converte falhas de acesso ao registro e a arquivos em resultado, sem derrubar as próximas etapas.</summary>
    public static OperationResult Guard(string what, Func<OperationResult> action)
    {
        try
        {
            return action();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            return OperationResult.Fail(OperationErrorCode.ElevationRequired, $"{what}: acesso negado.");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            return OperationResult.Fail(OperationErrorCode.RegistryError, $"{what}: {ex.Message}");
        }
    }

    /// <summary>Só abre a chave para escrita quando o valor existe.</summary>
    public static void DeleteIfPresent(this IRegistryService registry, string subKey, string name)
    {
        if (registry.GetString(Hive, subKey, name) is not null)
            registry.DeleteValue(Hive, subKey, name);
    }
}
