using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Serialization;
using WinProvision.Contracts.Security;

namespace WinProvision.Platform.LanDistribution;

/// <summary>Identidade deste nó na LAN (dados que aparecem em anúncios e em <c>/info</c>).</summary>
public sealed record LanNodeIdentity(string Alias, string DeviceModel, string DeviceType, string Fingerprint)
{
    public static LanNodeIdentity Create(string alias, string deviceModel) =>
        new(alias, deviceModel, "desktop", LanProtocol.NewFingerprint());

    /// <summary>Nó que recebe em HTTPS: certificado próprio, e o fingerprint anunciado é o SHA-256 dele.</summary>
    /// <remarks>
    /// Com <paramref name="path"/> e <paramref name="protector"/>, o certificado é guardado cifrado e reaproveitado:
    /// os outros dispositivos continuam reconhecendo este depois de reiniciar. Falha de leitura ou escrita gera um novo.
    /// </remarks>
    public static LanNodeIdentity CreateSecure(string alias, string deviceModel, string? path = null, IDataProtector? protector = null)
    {
        // Fora da thread STA da interface: o CryptoAPI ali trava a inicialização antes da janela.
        var (pfx, fingerprint) = Task.Run(() => LoadOrCreatePfx(path, protector)).GetAwaiter().GetResult();
        return new(alias, deviceModel, "desktop", fingerprint) { _certificate = new Lazy<X509Certificate2>(() => LoadForTls(pfx)) };
    }

    private Lazy<X509Certificate2>? _certificate;

    /// <summary>Quando presente, o servidor atende TLS (além de HTTP) e os anúncios dizem <c>https</c>.</summary>
    /// <remarks>
    /// Carregado só no primeiro uso: o Windows grava um arquivo de chave no perfil do usuário a cada carga, e a maioria
    /// das execuções nunca usa a LAN. Para saber se existe sem carregar, use <see cref="IsSecure"/>.
    /// </remarks>
    public X509Certificate2? Certificate => _certificate?.Value;

    /// <summary>Tem certificado próprio (atende HTTPS), sem carregá-lo.</summary>
    public bool IsSecure => _certificate is not null;

    internal bool IsCertificateLoaded => _certificate?.IsValueCreated == true;

    private static (byte[] Pfx, string Fingerprint) LoadOrCreatePfx(string? path, IDataProtector? protector)
    {
        if (path is null || protector is null)
            return Describe(CreatePfx());

        try
        {
            if (File.Exists(path) && protector.Unprotect(File.ReadAllBytes(path)) is { IsSuccess: true, Value: { } saved })
                return Describe(saved);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
        }

        var pfx = CreatePfx();
        try
        {
            if (protector.Protect(pfx) is { IsSuccess: true, Value: { } sealedPfx })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                File.WriteAllBytes(path, sealedPfx);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return Describe(pfx);
    }

    // Chave efêmera: basta para ler o fingerprint e não deixa arquivo no perfil do usuário.
    private static (byte[] Pfx, string Fingerprint) Describe(byte[] pfx)
    {
        using var certificate = X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.EphemeralKeySet);
        return (pfx, certificate.GetCertHashString(HashAlgorithmName.SHA256));
    }

    private static X509Certificate2 LoadForTls(byte[] pfx)
    {
        var certificate = Load(pfx);
        // Descartar é o que apaga o arquivo de chave que o Windows criou; o coletor não roda no fim do processo.
        AppDomain.CurrentDomain.ProcessExit += (_, _) => certificate.Dispose();
        return certificate;
    }

    // O TLS do Windows não aceita chave efêmera: tenta o armazenamento padrão primeiro e só usa efêmera quando não há perfil CNG carregado (ex.: sessão não interativa).
    private static X509Certificate2 Load(byte[] pfx)
    {
        try
        {
            return X509CertificateLoader.LoadPkcs12(pfx, null);
        }
        catch (CryptographicException)
        {
            return X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.EphemeralKeySet);
        }
    }

    private static byte[] CreatePfx()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=WinProvision LAN", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
        return generated.Export(X509ContentType.Pfx);
    }

    public LanDeviceInfo ToInfo(int port, bool download, bool? announce = null) =>
        new(Alias, LanProtocol.ProtocolVersion, DeviceModel, DeviceType, Fingerprint, port,
            IsSecure ? LanProtocol.SecureScheme : LanProtocol.Scheme, download, announce);
}

/// <summary>Objeto <c>info</c> do protocolo (anúncio UDP, <c>register</c> e <c>info</c>).</summary>
public sealed record LanDeviceInfo(
    [property: JsonPropertyName("alias")] string Alias,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("deviceModel")] string DeviceModel,
    [property: JsonPropertyName("deviceType")] string DeviceType,
    [property: JsonPropertyName("fingerprint")] string Fingerprint,
    [property: JsonPropertyName("port")] int Port,
    [property: JsonPropertyName("protocol")] string Protocol,
    [property: JsonPropertyName("download")] bool Download,
    [property: JsonPropertyName("announce")] bool? Announce);

/// <summary>Entrada do manifesto de <c>prepare-upload</c>. O SHA-256 é opcional no protocolo; o WinProvision sempre o envia.</summary>
public sealed record LanFileManifestEntry(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("fileName")] string FileName,
    [property: JsonPropertyName("size")] long Size,
    [property: JsonPropertyName("fileType")] string FileType,
    [property: JsonPropertyName("sha256")] string? Sha256);

public sealed record LanPrepareUploadRequest(
    [property: JsonPropertyName("info")] LanDeviceInfo? Info,
    [property: JsonPropertyName("files")] Dictionary<string, LanFileManifestEntry>? Files);

public sealed record LanPrepareUploadResponse(
    [property: JsonPropertyName("sessionId")] string SessionId,
    [property: JsonPropertyName("files")] Dictionary<string, string> Files);

/// <summary>Arquivo disponível para download no modo Seed (instalador em cache).</summary>
public sealed record LanSeedFile(string FileId, string FileName, string FullPath, long Size, string Sha256);

/// <summary>Descrição esperada de um arquivo semeado; o download só é aceito se bater com ela.</summary>
public sealed record LanSeedDescriptor(string FileId, string FileName, long Size, string Sha256);

/// <summary>Pedido de recebimento à espera de aceite: quem envia e o que será gravado.</summary>
public sealed record LanIncomingRequest(string Alias, string Address, IReadOnlyList<LanIncomingFile> Files);

public sealed record LanIncomingFile(string FileName, long Size);

public sealed record LanSendResult(string SessionId, int FilesSent);

/// <summary>
/// Entrada do catálogo de seeds (<c>GET /seeds</c>, extensão do WinProvision). Não expõe caminho local:
/// apenas identificador, nome, tamanho e SHA-256 do arquivo que o peer disponibiliza.
/// </summary>
public sealed record LanSeedCatalogEntry(
    [property: JsonPropertyName("fileId")] string FileId,
    [property: JsonPropertyName("fileName")] string FileName,
    [property: JsonPropertyName("size")] long Size,
    [property: JsonPropertyName("sha256")] string Sha256);

/// <summary>Corpo das respostas de erro, no formato do LocalSend.</summary>
internal sealed record LanErrorResponse([property: JsonPropertyName("message")] string Message);

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(LanDeviceInfo))]
[JsonSerializable(typeof(LanPrepareUploadRequest))]
[JsonSerializable(typeof(LanPrepareUploadResponse))]
[JsonSerializable(typeof(LanSeedCatalogEntry[]))]
[JsonSerializable(typeof(LanErrorResponse))]
internal sealed partial class LanJsonContext : JsonSerializerContext
{
}
