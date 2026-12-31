using System.Security.Principal;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.RemoteDesktop;

namespace WinProvision.Core.WindowsApi;

/// <summary>O usuário da sessão do Windows, que no UAC com outra conta não é o dono do processo.</summary>
public static class SessionUser
{
    private const uint CurrentSession = uint.MaxValue;

    /// <summary>Verdadeiro só quando dá para afirmar: sem usuário na sessão ou sem traduzir o nome, devolve falso.</summary>
    public static bool IsAnotherUser()
    {
        var user = Query(WTS_INFO_CLASS.WTSUserName);
        if (string.IsNullOrEmpty(user))
            return false;

        try
        {
            var domain = Query(WTS_INFO_CLASS.WTSDomainName);
            var account = string.IsNullOrEmpty(domain) ? new NTAccount(user) : new NTAccount(domain, user);
            var session = (SecurityIdentifier)account.Translate(typeof(SecurityIdentifier));
            using var process = WindowsIdentity.GetCurrent();
            return process.User is { } owner && !owner.Equals(session);
        }
        catch (Exception ex) when (ex is IdentityNotMappedException or SystemException)
        {
            return false;
        }
    }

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
