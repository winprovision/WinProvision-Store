namespace WinProvision.Core.Storage;

/// <summary>Tells whether an installed program was installed for all users, so changing it needs administrator rights.</summary>
public interface IInstallScopeProbe
{
    bool IsMachineWide(string packageId, string? displayName);

    /// <summary>True only when the program is known to be registered for the current user and not for all users.</summary>
    bool IsCurrentUserOnly(string packageId, string? displayName);
}
