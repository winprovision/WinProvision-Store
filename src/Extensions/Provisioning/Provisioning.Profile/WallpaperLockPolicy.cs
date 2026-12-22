using WinProvision.Contracts.Operations;
using WinProvision.Core.Storage;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>Política <c>NoChangingWallPaper</c> do usuário atual. Desligar remove o valor (totalmente reversível).</summary>
public sealed class WallpaperLockPolicy(IRegistryService registry)
{
    public const string SubKey = @"Software\Microsoft\Windows\CurrentVersion\Policies\ActiveDesktop";
    public const string ValueName = "NoChangingWallPaper";

    public OperationResult Apply(bool locked) => RegistryWrites.Guard("Política de bloqueio do papel de parede", () =>
    {
        if (locked)
            registry.SetDWord(RegistryWrites.Hive, SubKey, ValueName, 1);
        else
            registry.DeleteIfPresent(SubKey, ValueName);

        return OperationResult.Ok();
    });
}
