using WinProvision.Contracts.Operations;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>Um arquivo <c>.json</c> ou uma pasta com <c>profile.json</c> (disco local ou pendrive).</summary>
public sealed class LocalProfileSource(string path) : IProfileSource
{
    public const string FileName = "profile.json";

    public async Task<OperationResult<LoadedProfile>> LoadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var file = Path.GetFullPath(Directory.Exists(path) ? Path.Combine(path, FileName) : path);
            var info = new FileInfo(file);
            if (!info.Exists)
                return Fail(OperationErrorCode.InvalidArgument, $"perfil não encontrado: '{file}'.");
            if (info.Length > ProvisioningProfileSerializer.MaxBytes)
                return Fail(OperationErrorCode.InvalidArgument, "o perfil é grande demais.");

            var parsed = ProvisioningProfileSerializer.Parse(await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false));
            return parsed.IsSuccess
                ? OperationResults.Ok(new LoadedProfile(parsed.Value!, new Assets(info.DirectoryName!)))
                : Fail(parsed.ErrorCode, parsed.Message!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Fail(OperationErrorCode.InvalidArgument, $"não foi possível ler o perfil: {ex.Message}");
        }
    }

    private static OperationResult<LoadedProfile> Fail(OperationErrorCode code, string message) =>
        OperationResults.Fail<LoadedProfile>(code, message);

    private sealed class Assets(string baseDirectory) : IProfileAssets
    {
        public Task<OperationResult<string>> GetFileAsync(WallpaperItem item, CancellationToken cancellationToken = default)
        {
            if (item.RelativePath is not { } relative || !ProvisioningProfileValidator.IsSafeRelativePath(relative))
                return Task.FromResult(OperationResults.Fail<string>(OperationErrorCode.InvalidArgument,
                    "um perfil local precisa de relativePath em cada imagem."));

            var full = Path.GetFullPath(relative, baseDirectory);
            return Task.FromResult(File.Exists(full)
                ? OperationResults.Ok(full)
                : OperationResults.Fail<string>(OperationErrorCode.InvalidArgument, $"imagem não encontrada: '{relative}'."));
        }
    }
}
