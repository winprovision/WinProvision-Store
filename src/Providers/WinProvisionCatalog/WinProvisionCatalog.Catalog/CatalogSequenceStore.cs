using System.Text.Json;

namespace WinProvision.Providers.WinProvisionCatalog.Catalog;

/// <summary>
/// Persistência atômica em disco do maior <c>sequence</c> aceito para proteção anti-retrocesso.
/// </summary>
public sealed class CatalogSequenceStore
{
    private const string FileName = "sequence.json";
    private const string TempPrefix = "sequence.tmp-";

    private readonly string _filePath;
    private readonly Lock _gate = new();

    public CatalogSequenceStore(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var fullDir = Path.GetFullPath(directory);
        Directory.CreateDirectory(fullDir);
        _filePath = Path.Combine(fullDir, FileName);
    }

    public long? GetAcceptedSequence()
    {
        lock (_gate)
            return ReadStateLocked()?.Sequence;
    }

    internal CatalogSequenceState? GetState()
    {
        lock (_gate)
            return ReadStateLocked();
    }

    /// <summary>
    /// Verifica se <paramref name="sequence"/> não regride em relação ao maior valor já aceito.
    /// Só persiste quando chamado explicitamente após validação da assinatura.
    /// </summary>
    public bool IsAcceptable(long sequence)
    {
        if (sequence < 0)
            return false;

        lock (_gate)
        {
            var current = ReadStateLocked();
            return current is null || sequence >= current.Sequence;
        }
    }

    public bool TryAccept(long sequence, DateTimeOffset? generatedUtc = null)
    {
        if (sequence < 0)
            return false;

        lock (_gate)
        {
            var current = ReadStateLocked();
            if (current is not null && sequence < current.Sequence)
                return false;

            if (current is not null && sequence == current.Sequence && generatedUtc == current.GeneratedUtc)
                return true;

            var next = new CatalogSequenceState
            {
                Sequence = sequence,
                GeneratedUtc = generatedUtc
            };

            WriteStateAtomicallyLocked(next);
            return true;
        }
    }

    private CatalogSequenceState? ReadStateLocked()
    {
        if (!File.Exists(_filePath))
            return null;

        try
        {
            var bytes = File.ReadAllBytes(_filePath);
            var state = JsonSerializer.Deserialize(bytes, CatalogSequenceJsonContext.Default.CatalogSequenceState);
            return state is { Sequence: >= 0 } ? state : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void WriteStateAtomicallyLocked(CatalogSequenceState state)
    {
        var directory = Path.GetDirectoryName(_filePath)!;
        var tempPath = Path.Combine(directory, TempPrefix + Guid.NewGuid().ToString("N"));
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(state, CatalogSequenceJsonContext.Default.CatalogSequenceState);
            File.WriteAllBytes(tempPath, bytes);
            File.Move(tempPath, _filePath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
