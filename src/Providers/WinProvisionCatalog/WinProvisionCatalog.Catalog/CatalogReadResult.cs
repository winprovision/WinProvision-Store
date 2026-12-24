namespace WinProvision.Providers.WinProvisionCatalog.Catalog;

public enum CatalogFailureReason
{
    None = 0,
    Offline = 1,
    NetworkError = 2,
    InvalidUrl = 3,
    UnsafePath = 4,
    ResponseTooLarge = 5,
    DecompressedTooLarge = 6,
    UnsupportedSchema = 7,
    InvalidJson = 8,
    MissingPublicKey = 9,
    InvalidSignature = 10,
    SequenceRollback = 11,
    HashMismatch = 12,
    PackageNotFound = 13,
    SizeMismatch = 14
}

public sealed record CatalogReadResult<T>(
    T? Value,
    CatalogFailureReason FailureReason = CatalogFailureReason.None,
    string? ErrorMessage = null,
    bool FromCache = false)
{
    public bool IsSuccess => Value is not null && FailureReason == CatalogFailureReason.None;
}

public static class CatalogReadResults
{
    public static CatalogReadResult<T> Ok<T>(T value, bool fromCache = false) =>
        new(value, CatalogFailureReason.None, null, fromCache);

    public static CatalogReadResult<T> Fail<T>(CatalogFailureReason reason, string message) =>
        new(default, reason, message, false);
}
