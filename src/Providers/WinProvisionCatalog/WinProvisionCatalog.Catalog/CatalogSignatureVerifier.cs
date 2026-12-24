using System.Security.Cryptography;
using System.Text;

namespace WinProvision.Providers.WinProvisionCatalog.Catalog;

/// <summary>
/// Verifica a assinatura ECDSA P-256 (SHA-256, DER codificado em Base64) de <c>root.json</c>.
/// Sem chave pública válida, falha fechado (<see cref="CatalogFailureReason.MissingPublicKey"/>).
/// </summary>
public static class CatalogSignatureVerifier
{
    /// <summary>
    /// Chave pública de produção. A privada correspondente assina o catálogo e não entra em repositório.
    /// </summary>
    internal static readonly string ProductionPublicKeyPem = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE5O4RqfTPpkBqZmPnAbFlzMtLhQSE
        ZvypzPd7z6OsqK0afEMDESgKHlNUxvglCN1/rI50BDnesw3T1rFVnnmQzA==
        -----END PUBLIC KEY-----
        """;

    public static bool HasValidPublicKey(string? publicKeyPem)
    {
        if (string.IsNullOrWhiteSpace(publicKeyPem))
            return false;

        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(publicKeyPem);
            return ecdsa.KeySize == 256;
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            return false;
        }
    }

    public static CatalogFailureReason Verify(
        ReadOnlySpan<byte> rootBytes,
        ReadOnlySpan<byte> signatureFileBytes,
        string? publicKeyPem)
    {
        if (string.IsNullOrWhiteSpace(publicKeyPem))
            return CatalogFailureReason.MissingPublicKey;

        ECDsa ecdsa;
        try
        {
            ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(publicKeyPem);
            if (ecdsa.KeySize != 256)
            {
                ecdsa.Dispose();
                return CatalogFailureReason.MissingPublicKey;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            return CatalogFailureReason.MissingPublicKey;
        }

        using (ecdsa)
        {
            string base64;
            try
            {
                base64 = Encoding.UTF8.GetString(signatureFileBytes).Trim();
            }
            catch (ArgumentException)
            {
                return CatalogFailureReason.InvalidSignature;
            }

            if (string.IsNullOrEmpty(base64))
                return CatalogFailureReason.InvalidSignature;

            byte[] signatureDer;
            try
            {
                signatureDer = Convert.FromBase64String(base64);
            }
            catch (FormatException)
            {
                return CatalogFailureReason.InvalidSignature;
            }

            if (signatureDer.Length == 0)
                return CatalogFailureReason.InvalidSignature;

            try
            {
                var valid = ecdsa.VerifyData(
                    rootBytes,
                    signatureDer,
                    HashAlgorithmName.SHA256,
                    DSASignatureFormat.Rfc3279DerSequence);

                return valid ? CatalogFailureReason.None : CatalogFailureReason.InvalidSignature;
            }
            catch (CryptographicException)
            {
                return CatalogFailureReason.InvalidSignature;
            }
        }
    }
}
