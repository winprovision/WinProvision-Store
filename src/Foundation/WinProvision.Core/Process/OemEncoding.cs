using System.Runtime.InteropServices;
using System.Text;

namespace WinProvision.Core.Process;

/// <summary>
/// Página de código OEM do Windows, usada por diskpart, bcdboot e reagentc quando a saída é redirecionada
/// (850 em pt-BR, 437 em en-US).
/// </summary>
internal static partial class OemEncoding
{
    private static readonly Lazy<Encoding> LazyCurrent = new(() => Get((int)GetOEMCP()));

    public static Encoding Current => LazyCurrent.Value;

    /// <summary>UTF-8 quando a página não é uma das de um ou dois bytes do Windows.</summary>
    internal static Encoding Get(int codePage) =>
        CodePagesEncodingProvider.Instance.GetEncoding(codePage) ?? Encoding.UTF8;

    [LibraryImport("kernel32.dll")]
    private static partial uint GetOEMCP();
}
