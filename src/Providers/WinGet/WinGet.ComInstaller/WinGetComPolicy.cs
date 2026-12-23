namespace WinProvision.Providers.WinGet.ComInstaller;

/// <summary>Política da API COM sem interface, como o <c>UNIGETUI_WINGET_COM</c> do UniGetUI.</summary>
public static class WinGetComPolicy
{
    public const string EnvironmentVariable = "WINPROVISION_WINGET_COM";

    public static bool IsEnabled() => Parse(Environment.GetEnvironmentVariable(EnvironmentVariable));

    /// <summary>Só um "desligado" explícito desativa; qualquer outro valor mantém o padrão.</summary>
    public static bool Parse(string? value) =>
        value?.Trim().ToLowerInvariant() is not ("disabled" or "disable" or "off" or "false" or "0");
}
