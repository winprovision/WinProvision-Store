using System.Globalization;
using WinProvision.Core.Diagnostics;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>
/// Log persistente em <c>ProgramData</c>, com reserva em <c>LocalAppData</c> quando a primeira pasta nega escrita.
/// Falhar ao registrar nunca interrompe o provisionamento.
/// </summary>
public sealed class ProvisioningLog(params string[] candidates)
{
    public static ProvisioningLog Default { get; } = new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "WinProvision", "provisioning.log"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinProvision", "Logs", "provisioning.log"));

    /// <summary>Destinos possíveis; o histórico lê os que existirem.</summary>
    public IReadOnlyList<string> Paths => candidates;

    public void Write(string message)
    {
        var line = string.Create(CultureInfo.InvariantCulture,
            $"{DateTimeOffset.UtcNow:O} {LogSanitizer.Sanitize(message).ReplaceLineEndings(" ")}{Environment.NewLine}");
        foreach (var path in candidates)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.AppendAllText(path, line);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Tenta o próximo destino.
            }
        }
    }
}
