namespace WinProvision.Core.Storage;

/// <summary>Reconhece a tecnologia de um desinstalador pelo conteúdo do próprio executável.</summary>
public static class InstallerSignature
{
    // O stub do NSIS traz o manifesto "Nullsoft.NSIS.exehead" nos primeiros blocos do arquivo.
    private const int HeadBytes = 1024 * 1024;

    public static bool IsNsis(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var head = new byte[(int)Math.Min(stream.Length, HeadBytes)];
            stream.ReadExactly(head);
            return head.AsSpan().IndexOf("Nullsoft.NSIS"u8) >= 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}
