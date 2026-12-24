// Adaptado de UniGetUI.Avalonia.Infrastructure.PackageLink — Copyright (c) 2025 Martí Climent — MIT License.
// Origem: https://github.com/Devolutions/UniGetUI. Ver THIRD-PARTY-NOTICES.md (BLOCO-428).
using System.Text;

namespace WinProvision.Gui.Shared.Models;

/// <summary>
/// Link <c>winprovision://package?manager=…&amp;source=…&amp;id=…</c>. Só diz qual é o pacote: nunca traz URL de instalador,
/// argumentos ou opções, e abrir o link mostra os detalhes; instalar depende do clique do usuário.
/// </summary>
public sealed record PackageLink(string Id, string? Manager, string? Source, string? Name)
{
    private const string SchemePrefix = "winprovision:";
    private const string Action = "package";

    public const int MaxLinkLength = 2048;
    public const int MaxValueLength = 256;

    // O id chega de uma página qualquer e vai para a linha de comando dos gerenciadores.
    private static readonly System.Buffers.SearchValues<char> Forbidden = System.Buffers.SearchValues.Create("\"'`$;|&<>*?\\,()[]{}");

    /// <summary>Se o argumento usa o protocolo do aplicativo, válido ou não.</summary>
    public static bool IsLink(string? arg) => arg is not null && arg.StartsWith(SchemePrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>O primeiro link da linha de comando, próprio para o canal de uma linha; nulo sem link.</summary>
    public static string? FindIn(IReadOnlyList<string>? args) =>
        args?.FirstOrDefault(IsLink) is not { } link ? null
        : link.Length > MaxLinkLength || link.Any(char.IsControl) ? SchemePrefix
        : link;

    /// <summary>
    /// Nulo quando não é um link de pacote ou está malformado: sem <c>id</c>, parâmetro repetido, caractere proibido ou tamanho
    /// acima do limite. Parâmetros desconhecidos são ignorados, para um link mais novo abrir numa versão antiga.
    /// </summary>
    public static PackageLink? TryParse(string? link)
    {
        if (!IsLink(link) || link!.Length > MaxLinkLength)
            return null;

        var rest = link[SchemePrefix.Length..];
        if (rest.IndexOf('#') is >= 0 and var fragment)
            rest = rest[..fragment];
        var start = rest.IndexOf('?');
        // Aceita winprovision://package, winprovision:package e a barra final que alguns navegadores acrescentam.
        if (start < 0 || !rest[..start].Trim('/').Equals(Action, StringComparison.OrdinalIgnoreCase))
            return null;

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in rest[(start + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = pair.IndexOf('=');
            if (!TryDecode(separator < 0 ? pair : pair[..separator], out var key)
                || !TryDecode(separator < 0 ? "" : pair[(separator + 1)..], out var value)
                || !values.TryAdd(key, value))
                return null;
        }

        var parsed = Get("id") is { } id ? new PackageLink(id, Get("manager"), Get("source"), Get("name")) : null;
        return parsed is not null && (IsSafe(parsed.Id) || IsProductCode(parsed.Id)) && (parsed.Source is null || IsSafe(parsed.Source)) ? parsed : null;

        string? Get(string key) => values.TryGetValue(key, out var value) && value.Trim() is { Length: > 0 } trimmed ? trimmed : null;
    }

    /// <summary>Link do pacote; nulo quando ele só existe neste computador ou não caberia num link válido.</summary>
    public static string? For(PackageRow package)
    {
        ArgumentNullException.ThrowIfNull(package);
        if (PackageRow.IsLocalWindowsIdentity(package.Identity))
            return null;

        var uri = new StringBuilder($"{SchemePrefix}//{Action}?manager={Uri.EscapeDataString(package.Identity.ProviderId)}");
        if (package.Identity.Source is { Length: > 0 } source)
            uri.Append("&source=").Append(Uri.EscapeDataString(source));
        uri.Append("&id=").Append(Uri.EscapeDataString(package.Id));
        // O nome só aparece enquanto o pacote é procurado.
        if (package.Name.Length <= MaxValueLength && !package.Name.Any(char.IsControl))
            uri.Append("&name=").Append(Uri.EscapeDataString(package.Name));
        var link = uri.ToString();
        return TryParse(link) is null ? null : link;
    }

    public string DisplayName => Name is null || Name.Equals(Id, StringComparison.OrdinalIgnoreCase) ? Id : $"{Name} ({Id})";

    private static bool IsSafe(string value) => value[0] is not ('-' or '/' or '@') && !value.AsSpan().ContainsAny(Forbidden);

    // Um .msi sem id próprio é identificado pelo código {GUID} do Windows Installer: só hexadecimais entre as chaves.
    private static bool IsProductCode(string value) => Guid.TryParseExact(value, "B", out _);

    private static bool TryDecode(string raw, out string decoded)
    {
        decoded = Uri.UnescapeDataString(raw.Replace('+', ' '));
        return decoded.Length <= MaxValueLength && !decoded.Any(char.IsControl);
    }
}
