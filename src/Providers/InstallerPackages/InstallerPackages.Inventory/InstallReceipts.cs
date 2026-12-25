// Adaptado de UniGetUI.PackageEngine.Managers.WinInstaller.Internal.InstallReceipts — Copyright (c) 2025 Martí Climent — MIT License.
// Origem: https://github.com/Devolutions/UniGetUI. Ver THIRD-PARTY-NOTICES.md (BLOCO-429).
using System.Text.Json;
using System.Text.Json.Serialization;
using WinProvision.Core.Diagnostics;
using WinProvision.Providers.InstallerPackages.Interop;

namespace WinProvision.Providers.InstallerPackages.Inventory;

/// <summary>
/// Versão do feed de cada pacote instalado por aqui. Muitos instaladores registram no Windows uma versão diferente da
/// publicada; sem o recibo, a mesma atualização seria oferecida para sempre.
/// </summary>
public sealed class InstallReceipts(string path)
{
    private readonly Lock _gate = new();

    /// <summary>A versão instalada, em termos do feed. Vale a do registro quando o programa mudou depois do recibo.</summary>
    public string InstalledVersion(string packageId, ArpEntry entry)
    {
        var registered = entry.DisplayVersion ?? "0";
        lock (_gate)
        {
            return Load().FirstOrDefault(r => string.Equals(r.Id, packageId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(r.Key, entry.Key, StringComparison.OrdinalIgnoreCase)
                && r.RegisteredVersion == registered)?.FeedVersion ?? registered;
        }
    }

    /// <summary>A entrada do Windows que a instalação deste pacote criou, quando o nome dela não permite reconhecê-la.</summary>
    public string? LearnedKey(string packageId)
    {
        lock (_gate)
        {
            return Load().FirstOrDefault(r => r.Learned && string.Equals(r.Id, packageId, StringComparison.OrdinalIgnoreCase))?.Key;
        }
    }

    public void Record(string packageId, ArpEntry entry, string feedVersion, bool learned = false)
    {
        lock (_gate)
        {
            var receipts = Load().Where(r => !string.Equals(r.Id, packageId, StringComparison.OrdinalIgnoreCase)).ToList();
            if (learned || entry.DisplayVersion != feedVersion)
                receipts.Add(new InstallReceipt { Id = packageId, Key = entry.Key, RegisteredVersion = entry.DisplayVersion ?? "0", FeedVersion = feedVersion, Learned = learned });
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(receipts.ToArray(), InstallReceiptJsonContext.Default.InstallReceiptArray));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn($"Não foi possível guardar a versão instalada de {packageId}: {ex.Message}");
            }
        }
    }

    private InstallReceipt[] Load()
    {
        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize(File.ReadAllBytes(path), InstallReceiptJsonContext.Default.InstallReceiptArray) ?? []
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }
}

internal sealed class InstallReceipt
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("key")]
    public required string Key { get; init; }

    [JsonPropertyName("registeredVersion")]
    public required string RegisteredVersion { get; init; }

    [JsonPropertyName("feedVersion")]
    public required string FeedVersion { get; init; }

    [JsonPropertyName("learned")]
    public bool Learned { get; init; }
}

[JsonSerializable(typeof(InstallReceipt[]))]
internal sealed partial class InstallReceiptJsonContext : JsonSerializerContext;
