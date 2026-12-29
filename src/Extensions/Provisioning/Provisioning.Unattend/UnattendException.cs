namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Erro de validação ou geração do arquivo de resposta.</summary>
public sealed class UnattendException(string message) : InvalidOperationException(message);
