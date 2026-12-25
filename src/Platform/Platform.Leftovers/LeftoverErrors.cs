using System.ComponentModel;

namespace WinProvision.Platform.Leftovers;

/// <summary>
/// Códigos devolvidos ao remover uma sobra. Os de SHFileOperation têm tabela própria e não são erros Win32:
/// https://learn.microsoft.com/windows/win32/api/shellapi/nf-shellapi-shfileoperationw
/// </summary>
internal static class LeftoverErrors
{
    /// <summary>DE_OPCANCELLED: a operação parou sem concluir.</summary>
    public const int Interrupted = 0x75;

    public const int ServiceMissing = 1060;
    public const int ServiceBusy = 1061;
    public const int ServiceNotActive = 1062;
    public const int ServiceMarkedForDelete = 1072;

    /// <summary>Limite de MAX_PATH da Lixeira: repetir ou elevar não resolve.</summary>
    public static bool IsPathTooLong(int code) => code is 0x79 or 0x81 or 0xB7 or 206;

    public static bool IsAccessDenied(int code) => code is 5 or 0x78;

    public static bool IsInUse(int code) => code is 32 or 33;

    public static string Describe(int code)
    {
        var cause = code switch
        {
            _ when IsPathTooLong(code) => "O caminho passa do limite de 260 caracteres da Lixeira.",
            _ when IsAccessDenied(code) => "Acesso negado.",
            // O código não diz se quem está ocupado é o item ou a própria Lixeira.
            _ when IsInUse(code) => "O item ou a Lixeira está em uso.",
            Interrupted => "O Windows interrompeu o envio para a Lixeira.",
            // Inclui 124 (DE_INVALIDFILES), que o Windows também devolve quando há um arquivo preso dentro da pasta.
            (>= 0x71 and <= 0x88) or 0x402 or >= 0x10000 => "A Lixeira recusou o item.",
            _ => new Win32Exception(code).Message
        };
        return $"{cause} (código {code})";
    }

    public static string Describe(int code, LeftoverLock? held, string target)
    {
        if (held is null)
            return Describe(code);

        var file = held.File is null || held.File.Equals(target, StringComparison.OrdinalIgnoreCase)
            ? "Em uso" : $"Arquivo em uso: {Path.GetRelativePath(target, held.File)}";
        return held.Programs.Count == 0
            ? $"{file}. (código {code})"
            : $"{file}. Aberto por: {string.Join(", ", held.Programs)}. (código {code})";
    }
}
