using WinProvision.Contracts.Operations;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>Um arquivo <c>.json</c> ou uma pasta com <c>profile.json</c> (disco local ou pendrive).</summary>
public sealed class LocalProfileSource(string path, IProfileAssets? remoteAssets = null) : IProfileSource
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
                ? OperationResults.Ok(new LoadedProfile(parsed.Value!, new Assets(info.DirectoryName!, remoteAssets)))
                : Fail(parsed.ErrorCode, parsed.Message!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Fail(OperationErrorCode.InvalidArgument, $"não foi possível ler o perfil: {ex.Message}");
        }
    }

    private static OperationResult<LoadedProfile> Fail(OperationErrorCode code, string message) =>
        OperationResults.Fail<LoadedProfile>(code, message);

    /// <summary>Imagens só com <c>remoteRef</c> vêm de <paramref name="remote"/>, quando informado.</summary>
    private sealed class Assets(string baseDirectory, IProfileAssets? remote) : IProfileAssets
    {
        public Task<OperationResult<string>> GetFileAsync(ProfileFileRef item, CancellationToken cancellationToken = default)
        {
            if (item.RelativePath is null && item.RemoteRef is not null && remote is not null)
                return remote.GetFileAsync(item, cancellationToken);
            if (item.RelativePath is not { } relative || !ProvisioningProfileValidator.IsSafeRelativePath(relative))
                return Task.FromResult(OperationResults.Fail<string>(OperationErrorCode.InvalidArgument,
                    "um perfil local precisa de relativePath em cada arquivo."));

            var full = Path.GetFullPath(relative, baseDirectory);
            return Task.FromResult(File.Exists(full)
                ? OperationResults.Ok(full)
                : OperationResults.Fail<string>(OperationErrorCode.InvalidArgument, $"arquivo não encontrado: '{relative}'."));
        }
    }
}
