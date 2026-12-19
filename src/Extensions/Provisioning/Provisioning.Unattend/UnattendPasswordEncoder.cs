using System.Text;

namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>
/// Forma ofuscada que o Windows Setup aceita com <c>PlainText=false</c>: Base64 do UTF-16LE da senha seguida do
/// nome do elemento (<c>Password</c> ou <c>AdministratorPassword</c>). É ofuscação, não criptografia.
/// </summary>
public static class UnattendPasswordEncoder
{
    public const string PasswordSuffix = "Password";
    public const string AdministratorPasswordSuffix = "AdministratorPassword";

    public static string Encode(string password, string elementName) =>
        Convert.ToBase64String(Encoding.Unicode.GetBytes(password + elementName));

    /// <summary>Devolve <c>null</c> quando o texto não é Base64 ou não termina com o sufixo esperado.</summary>
    public static string? Decode(string value, string elementName)
    {
        ArgumentNullException.ThrowIfNull(value);
        var buffer = new byte[value.Length];
        if (!Convert.TryFromBase64String(value, buffer, out var written) || written % 2 != 0)
            return null;

        var text = Encoding.Unicode.GetString(buffer, 0, written);
        return text.EndsWith(elementName, StringComparison.Ordinal) ? text[..^elementName.Length] : null;
    }
}
