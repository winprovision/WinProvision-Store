using System.Security.Claims;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;

namespace WinProvision.Core.Storage;

/// <summary>
/// Diz antes de executar se um desinstalador registrado vai exigir administrador. O WinGet pode iniciá-lo pelo shell,
/// que abre um UAC próprio; sabendo antes, o pedido passa pelo Elevator.
/// </summary>
public static partial class UninstallerElevation
{
    // Limite de leitura: os stubs de desinstalação ficam bem abaixo disso.
    private const int MaxBytes = 8 * 1024 * 1024;
    private const int MaxElementBytes = 256;
    private const string AdministratorsSid = "S-1-5-32-544";

    /// <summary>Verdadeiro para entradas de todos os usuários e para executáveis cujo manifesto pede administrador.</summary>
    public static bool IsNeeded(string arpId)
    {
        if (ArpRegistryReader.TryReadUninstallInfo(arpId) is not { } info)
            return false;

        return info.IsMachineWide
            || RequestsAdministrator(info.UninstallString)
            || RequestsAdministrator(info.QuietUninstallString);
    }

    private static bool RequestsAdministrator(string? commandLine)
    {
        if (!LocalUninstallPlanner.TrySplitCommandLine(commandLine, out var executable, out _))
            return false;

        try
        {
            using var stream = new FileStream(executable, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var image = new byte[(int)Math.Min(stream.Length, MaxBytes)];
            stream.ReadExactly(image);
            return RequestsAdministrator(image, IsAdministratorAccount);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Sem leitura não há prova; o erro 740 ainda é tratado na execução.
            return false;
        }
    }

    /// <summary>Lê o nível pedido no manifesto embutido. "highest…" só abre UAC para quem é administrador da máquina.</summary>
    internal static bool RequestsAdministrator(ReadOnlySpan<byte> image, Func<bool> isAdministratorAccount)
    {
        var marker = "requestedExecutionLevel"u8;
        for (var at = image.IndexOf(marker); at >= 0; at = image.IndexOf(marker))
        {
            image = image[(at + marker.Length)..];
            var element = Encoding.ASCII.GetString(image[..Math.Min(image.Length, MaxElementBytes)]);
            if (LevelRegex().Match(element) is not { Success: true } match)
                continue;

            var level = match.Groups[1].Value;
            return level.StartsWith("require", StringComparison.OrdinalIgnoreCase)
                || (level.StartsWith("highest", StringComparison.OrdinalIgnoreCase) && isAdministratorAccount());
        }

        return false;
    }

    // Sem elevação, o grupo Administradores aparece no token só para negar acesso.
    private static bool IsAdministratorAccount()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.Claims.Any(claim => claim.Type == ClaimTypes.DenyOnlySid && claim.Value == AdministratorsSid);
    }

    [GeneratedRegex("""^[^>]*?\blevel\s*=\s*["']([A-Za-z]+)["']""")]
    private static partial Regex LevelRegex();
}
