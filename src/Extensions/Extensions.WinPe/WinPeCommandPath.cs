using System.Buffers;

namespace WinProvision.Extensions.WinPe;

internal static class WinPeCommandPath
{
    // O caminho atravessa o cmd.exe: estes caracteres mudariam o comando mesmo vindo como argumento separado.
    private static readonly SearchValues<char> CmdMetacharacters = SearchValues.Create("&|<>^%!\"");

    public static bool IsSafe(string? path) =>
        !string.IsNullOrWhiteSpace(path)
        && Path.IsPathFullyQualified(path)
        && !path.AsSpan().ContainsAny(CmdMetacharacters);
}
