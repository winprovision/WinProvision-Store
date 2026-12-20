namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>Arquivo de um repositório: <c>owner/repo/caminho[@ref]</c>. Não admite URL, então não carrega credenciais.</summary>
public sealed record GitHubFileRef(string Owner, string Repository, string Path, string? Ref)
{
    public static bool TryParse(string? value, out GitHubFileRef result)
    {
        result = null!;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        string? reference = null;
        var at = value.LastIndexOf('@');
        if (at >= 0)
        {
            reference = value[(at + 1)..];
            value = value[..at];
            if (!ProvisioningProfileValidator.IsSafeRelativePath(reference))
                return false;
        }

        if (!ProvisioningProfileValidator.IsSafeRelativePath(value))
            return false;

        var parts = value.Split('/', 3);
        if (parts.Length < 3)
            return false;

        result = new(parts[0], parts[1], parts[2], reference);
        return true;
    }
}
