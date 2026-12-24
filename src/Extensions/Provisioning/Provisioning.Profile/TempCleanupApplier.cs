using System.Security;
using WinProvision.Contracts.Operations;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>
/// Remove arquivos antigos das pastas temporárias padrão. Não usa a variável TEMP, que pode apontar para
/// uma pasta com documentos, não segue junções e não pede administrador.
/// </summary>
public sealed class TempCleanupApplier(string? userTemp = null, string? windowsTemp = null, TimeProvider? clock = null)
{
    private readonly string _userTemp = userTemp
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp");
    private readonly string _windowsTemp = windowsTemp
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp");
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public Task<OperationResult> ApplyAsync(TempCleanupSection section, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(section);
        var days = Math.Clamp(section.MinimumAgeDays ?? TempCleanupSection.DefaultAgeDays, 1, TempCleanupSection.MaxAgeDays);
        var cutoff = _clock.GetUtcNow().UtcDateTime - TimeSpan.FromDays(days);
        return Task.Run(() =>
        {
            if (section.UserTemp == true)
                Clean(_userTemp, cutoff, cancellationToken);
            if (section.WindowsTemp == true)
                Clean(_windowsTemp, cutoff, cancellationToken);
            return OperationResult.Ok();
        }, cancellationToken);
    }

    private static void Clean(string root, DateTime cutoff, CancellationToken cancellationToken)
    {
        var directory = new DirectoryInfo(root);
        if (!directory.Exists || directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
            return;

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        foreach (var file in directory.EnumerateFiles("*", options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (file.LastWriteTimeUtc < cutoff && file.CreationTimeUtc < cutoff)
                    file.Delete();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                // Em uso ou sem permissão: fica.
            }
        }
    }
}
