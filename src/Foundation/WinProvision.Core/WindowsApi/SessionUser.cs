using System.Security.Principal;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.RemoteDesktop;

namespace WinProvision.Core.WindowsApi;

/// <summary>O usuário da sessão do Windows, que no UAC com outra conta não é o dono do processo.</summary>
public static class SessionUser
{
    private const uint CurrentSession = uint.MaxValue;

    /// <summary>
    /// Se o processo é de outra conta que não a da sessão. Quando não dá para saber (o Windows não informa o usuário, como na
    /// sessão 0, ou o nome não é traduzido e não confere com o do processo), um processo elevado responde verdadeiro, para
    /// não instalar na conta errada; sem elevação, falso.
    /// </summary>
    public static bool IsAnotherUser()
    {
        using var process = WindowsIdentity.GetCurrent();
        return IsAnotherUser(Query(WTS_INFO_CLASS.WTSUserName), Query(WTS_INFO_CLASS.WTSDomainName), Translate,
            process.User, () => process.Name, Environment.IsPrivilegedProcess);
    }

    internal static bool IsAnotherUser(string? user, string? domain, Func<NTAccount, SecurityIdentifier> translate,
        SecurityIdentifier? owner, Func<string> ownerName, bool elevated)
    {
        if (string.IsNullOrEmpty(user))
            return elevated;

        var account = string.IsNullOrEmpty(domain) ? new NTAccount(user) : new NTAccount(domain, user);
        try
        {
            var session = translate(account);
            return owner is null ? elevated : !owner.Equals(session);
        }
        catch (Exception ex) when (ex is IdentityNotMappedException or SystemException)
        {
            // Contas de domínio ou da nuvem sem tradução: o nome igual ao do processo ainda confirma que é a mesma.
            return !HasName(account, ownerName) && elevated;
        }
    }

    // O nome do processo também é traduzido pelo Windows e pode falhar como o da sessão.
    private static bool HasName(NTAccount account, Func<string> ownerName)
    {
        try
        {
            return string.Equals(account.Value, ownerName(), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IdentityNotMappedException or SystemException)
        {
            return false;
        }
    }

    private static SecurityIdentifier Translate(NTAccount account) =>
        (SecurityIdentifier)account.Translate(typeof(SecurityIdentifier));

    /// <summary>
    /// Se a conta do processo é administradora. Sem elevação, o grupo Administradores continua no token como
    /// "só para negar", por isso <c>IsInRole</c> não basta.
    /// </summary>
    public static bool IsAdministratorAccount()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null).Value;
        return identity.IsSystem || identity.Claims.Any(claim => claim.Value == administrators);
    }

    private static unsafe string? Query(WTS_INFO_CLASS info)
    {
        PWSTR buffer = default;
        uint bytes = 0;
        if (!PInvoke.WTSQuerySessionInformation(HANDLE.Null, CurrentSession, info, &buffer, &bytes))
            return null;

        try
        {
            return buffer.ToString();
        }
        finally
        {
            PInvoke.WTSFreeMemory(buffer.Value);
        }
    }
}
