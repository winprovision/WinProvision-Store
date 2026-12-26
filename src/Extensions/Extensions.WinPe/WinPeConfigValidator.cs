using System.Buffers;
using System.Text.RegularExpressions;
using WinProvision.Contracts.WinPe;

namespace WinProvision.Extensions.WinPe;

public sealed record WinPeConfigIssue(string Code, string Message);

public sealed record WinPeConfigValidationResult(
    IReadOnlyList<WinPeConfigIssue> Errors,
    IReadOnlyList<WinPeConfigIssue> Warnings)
{
    public bool IsValid => Errors.Count == 0;
}

/// <summary>Valida uma configuração <c>winpe-config.json</c> antes de gerar a mídia ou tocar em discos.</summary>
public static partial class WinPeConfigValidator
{
    private static readonly SearchValues<char> InvalidRelativePathChars = SearchValues.Create(":*?\"<>|");
    private static readonly SearchValues<char> InvalidFileNameChars = SearchValues.Create(Path.GetInvalidFileNameChars());
    private static readonly SearchValues<char> InvalidVolumeLabelChars = SearchValues.Create("\\/:*?\"<>|");
    private static readonly SearchValues<char> InvalidUncSegmentChars = SearchValues.Create(":*?\"<>|");

    [GeneratedRegex("^[a-z]{2,3}(-[A-Za-z0-9]{2,8}){0,2}$")]
    private static partial Regex LanguagePattern();

    [GeneratedRegex("^[a-z]{2,3}(-[a-z0-9]{2,8}){0,2}$", RegexOptions.IgnoreCase)]
    private static partial Regex CatalogLanguagePattern();

    [GeneratedRegex("^[0-9a-fA-F]{4}:([0-9a-fA-F]{8}|\\{[0-9A-Fa-f-]{36}\\}\\{[0-9A-Fa-f-]{36}\\})$")]
    private static partial Regex KeyboardPattern();

    [GeneratedRegex("^[A-Za-z0-9 ._()+-]+$")]
    private static partial Regex TimeZonePattern();

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9]*$")]
    private static partial Regex EditionIdPattern();

    public static WinPeConfigValidationResult Validate(WinPeAutonomousConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var errors = new List<WinPeConfigIssue>();
        var warnings = new List<WinPeConfigIssue>();
        void Error(string code, string message) => errors.Add(new(code, message));
        void Warn(string code, string message) => warnings.Add(new(code, message));

        if (config.SchemaVersion != WinPeAutonomousConfig.CurrentSchemaVersion)
            Error("schema.version", $"Versão de esquema não suportada: {config.SchemaVersion}. Esperada: {WinPeAutonomousConfig.CurrentSchemaVersion}.");

        if (!Enum.IsDefined(config.Mode))
            Error("mode.invalid", "Modo de execução inválido.");
        else if (config.Mode == WinPeExecutionMode.Interactive)
            // O agente só sabe instalar sozinho: aceitar "interativo" formataria o disco sem perguntar.
            Error("mode.interactiveUnavailable", "O modo interativo ainda não está disponível. Use o modo autônomo.");

        if (config.MediaId == Guid.Empty)
            Error("mediaId.empty", "O identificador da mídia (mediaId) não pode ser vazio.");

        CheckLocale(config.Locale, Error);
        CheckImage(config.Image, Error);
        CheckDisk(config.Disk, Error, Warn);
        CheckNetwork(config.Network, config.Image, config.Ffu, Error, Warn);
        CheckFfu(config.Ffu, Error, Warn);
        CheckMediaPaths(config, Error);
        CheckSafety(config.Safety, Error, Warn);
        CheckBehavior(config.Behavior, Error);
        CheckWinPeBuild(config.WinPe, Error);

        return new(errors, warnings);
    }

    private static void CheckLocale(WinPeLocaleConfig? locale, Action<string, string> error)
    {
        if (locale is null)
        {
            error("locale.missing", "A seção 'locale' é obrigatória.");
            return;
        }

        if (string.IsNullOrWhiteSpace(locale.Language) || !LanguagePattern().IsMatch(locale.Language))
            error("locale.language", $"Idioma inválido: '{locale.Language}'.");

        if (string.IsNullOrWhiteSpace(locale.Keyboard) || !KeyboardPattern().IsMatch(locale.Keyboard))
            error("locale.keyboard", $"Layout de teclado inválido: '{locale.Keyboard}'.");

        if (string.IsNullOrWhiteSpace(locale.TimeZone) || !TimeZonePattern().IsMatch(locale.TimeZone))
            error("locale.timeZone", $"Fuso horário inválido: '{locale.TimeZone}'.");
    }

    private static void CheckImage(WinPeImageConfig? image, Action<string, string> error)
    {
        if (image is null)
        {
            error("image.missing", "A seção 'image' é obrigatória.");
            return;
        }

        if (!Enum.IsDefined(image.Source))
            error("image.source", "Origem de imagem inválida.");

        if (image.Download is null)
        {
            error("image.download.missing", "A seção 'image.download' é obrigatória.");
        }
        else
        {
            if (!Enum.IsDefined(image.Download.Release))
                error("image.download.release", "Versão do Windows inválida.");

            if (!Enum.IsDefined(image.Download.Strategy))
                error("image.download.strategy", "Estratégia de download inválida.");

            if (image.Source == WinPeImageSource.DownloadEsd)
            {
                if (string.IsNullOrWhiteSpace(image.Download.LanguageCode)
                    || !CatalogLanguagePattern().IsMatch(image.Download.LanguageCode))
                    error("image.download.languageCode", $"Código de idioma de download inválido: '{image.Download.LanguageCode}'.");

                if (!string.Equals(image.Download.Architecture, "x64", StringComparison.OrdinalIgnoreCase))
                    error("image.download.architecture", $"Arquitetura não suportada: '{image.Download.Architecture}'. Apenas 'x64' é aceita.");

                if (string.IsNullOrWhiteSpace(image.Download.EditionId)
                    || !EditionIdPattern().IsMatch(image.Download.EditionId))
                    error("image.download.editionId", $"EditionId inválido ou vazio para download: '{image.Download.EditionId}'.");
            }
        }

        if (image.Local is null)
        {
            error("image.local.missing", "A seção 'image.local' é obrigatória.");
            return;
        }

        if (!string.IsNullOrEmpty(image.Local.FileName) && !IsSafeImageFileName(image.Local.FileName))
            error("image.local.fileName", $"Nome de arquivo de imagem local inválido: '{image.Local.FileName}'.");

        if (image.Local.SearchDirs is null)
        {
            error("image.local.searchDirs", "A lista 'image.local.searchDirs' é obrigatória.");
        }
        else
        {
            if (image.Source == WinPeImageSource.LocalMedia && image.Local.SearchDirs.Count == 0)
                error("image.local.searchDirs.empty", "Informe ao menos um diretório relativo em 'image.local.searchDirs'.");

            foreach (var dir in image.Local.SearchDirs)
            {
                if (!IsSafeRelativePath(dir))
                    error("image.local.searchDirs.path", $"Caminho relativo inseguro em 'image.local.searchDirs': '{dir}'.");
            }
        }

        if (image.Local.EditionIndex is <= 0)
            error("image.local.editionIndex", "O índice da edição local deve ser maior ou igual a 1.");

        if (!string.IsNullOrEmpty(image.Local.EditionId) && !EditionIdPattern().IsMatch(image.Local.EditionId))
            error("image.local.editionId", $"EditionId local inválido: '{image.Local.EditionId}'.");

        if (image.Source == WinPeImageSource.LocalMedia
            && string.IsNullOrWhiteSpace(image.Local.EditionId)
            && image.Local.EditionIndex is null)
        {
            error("image.local.editionRequired", "Informe 'editionId' ou 'editionIndex' para a imagem local.");
        }

        if (!string.IsNullOrEmpty(image.Local.ExpectedSha256) && !IsSha256(image.Local.ExpectedSha256))
            error("image.local.expectedSha256", "O hash SHA-256 esperado da imagem local deve ter 64 caracteres hexadecimais.");
    }

    private static void CheckDisk(
        WinPeDiskConfig? disk,
        Action<string, string> error,
        Action<string, string> warn)
    {
        if (disk is null)
        {
            error("disk.missing", "A seção 'disk' é obrigatória.");
            return;
        }

        if (!Enum.IsDefined(disk.WipeScope))
            error("disk.wipeScope", "Escopo de formatação inválido.");

        if (!Enum.IsDefined(disk.OsDisk))
            error("disk.osDisk", "Preferência de disco do Windows inválida.");

        if (!Enum.IsDefined(disk.OsDiskTieBreaker))
            error("disk.osDiskTieBreaker", "Critério de desempate do disco do Windows inválido.");

        if (!Enum.IsDefined(disk.Layout))
            error("disk.layout", "Layout de partição inválido.");

        if (!Enum.IsDefined(disk.Recovery))
            error("disk.recovery", "Modo da partição de recuperação inválido.");

        if (disk.WipeScope != WinPeWipeScope.OsDiskOnly && string.IsNullOrWhiteSpace(disk.SecondaryDataLabelPrefix))
            error("disk.secondaryDataLabelPrefix", "O prefixo de rótulo dos discos secundários não pode ser vazio.");
        else if (!string.IsNullOrEmpty(disk.SecondaryDataLabelPrefix) && !IsValidVolumeLabelPrefix(disk.SecondaryDataLabelPrefix))
            error("disk.secondaryDataLabelPrefix", $"Prefixo de rótulo NTFS inválido: '{disk.SecondaryDataLabelPrefix}'.");

        if (disk.SystemPartitionMb is < 100 or > 4096)
            error("disk.systemPartitionMb", "A partição de sistema deve ter entre 100 e 4096 MB.");

        if (disk.Recovery == WinPeRecoveryMode.Partition && disk.RecoveryPartitionMb is < 300 or > 20000)
            error("disk.recoveryPartitionMb", "A partição de recuperação deve ter entre 300 e 20000 MB.");

        if (disk.MinimumOsDiskGb < 32)
            error("disk.minimumOsDiskGb", "O tamanho mínimo do disco do Windows deve ser de pelo menos 32 GB.");

        if ((disk.WipeScope == WinPeWipeScope.AllHdd && disk.OsDisk is WinPeOsDiskPolicy.Nvme or WinPeOsDiskPolicy.SataSsd)
            || (disk.WipeScope == WinPeWipeScope.AllSsd && disk.OsDisk == WinPeOsDiskPolicy.Hdd))
        {
            warn("disk.osDiskAlwaysWiped", "O disco do Windows sempre entra na formatação, mesmo quando sua classe difere de 'wipeScope'.");
        }

        if (disk.PagingFile is null)
        {
            error("disk.pagingFile.missing", "A seção 'disk.pagingFile' é obrigatória.");
            return;
        }

        if (!Enum.IsDefined(disk.PagingFile.Mode))
            error("disk.pagingFile.mode", "Modo do arquivo de paginação inválido.");

        if (disk.PagingFile.Mode == WinPePagingFileMode.Custom
            && (disk.PagingFile.InitialMb < 16 || disk.PagingFile.MaximumMb < disk.PagingFile.InitialMb))
        {
            error("disk.pagingFile.size", "O tamanho máximo do arquivo de paginação deve ser maior ou igual ao inicial (mínimo de 16 MB).");
        }
    }

    private static void CheckNetwork(
        WinPeNetworkConfig? network,
        WinPeImageConfig? image,
        WinPeFfuConfig? ffu,
        Action<string, string> error,
        Action<string, string> warn)
    {
        if (network is null)
        {
            error("network.missing", "A seção 'network' é obrigatória.");
            return;
        }

        if (network.WaitTimeoutSeconds is < 10 or > 600)
            error("network.waitTimeoutSeconds", "O tempo limite de rede deve estar entre 10 e 600 segundos.");

        var requiresNetwork = image?.Source == WinPeImageSource.DownloadEsd
            || ffu is { Enabled: true, Destination.Mode: WinPeFfuDestinationMode.NetworkShare };

        if (requiresNetwork && !network.TestBeforeFormat)
            error("network.testBeforeFormat", "O teste de rede antes de alterar partições é obrigatório quando há download de imagem ou backup em rede.");

        if (network.TestEndpoints is null)
        {
            error("network.testEndpoints", "A lista 'network.testEndpoints' é obrigatória.");
        }
        else
        {
            if ((requiresNetwork || network.TestBeforeFormat) && network.TestEndpoints.Count == 0)
                error("network.testEndpoints.empty", "Informe ao menos um endpoint HTTPS em 'network.testEndpoints'.");

            foreach (var endpoint in network.TestEndpoints)
            {
                if (!IsAbsoluteSchemeUri(endpoint, allowHttp: false))
                    error("network.testEndpoints.invalid", $"Endpoint de teste inválido (exige https://): '{endpoint}'.");
            }
        }

        if (network.Proxy is null)
        {
            error("network.proxy.missing", "A seção 'network.proxy' é obrigatória.");
        }
        else if (network.Proxy.Enabled)
        {
            if (!IsAbsoluteSchemeUri(network.Proxy.Url, allowHttp: true))
                error("network.proxy.url", "A URL do proxy deve ser absoluta (http:// ou https://).");

            if (!string.IsNullOrEmpty(network.Proxy.Password))
                warn("network.proxy.plainTextPassword", "A senha do proxy fica gravada em texto claro na mídia, pois o WinPE não decifra DPAPI.");
        }

        if (network.Ntp is null)
        {
            error("network.ntp.missing", "A seção 'network.ntp' é obrigatória.");
        }
        else if (network.Ntp.Enabled)
        {
            if (network.Ntp.MaxDriftMinutes < 1)
                error("network.ntp.maxDriftMinutes", "O desvio máximo de relógio (maxDriftMinutes) deve ser maior ou igual a 1.");

            if (network.Ntp.Servers is null || network.Ntp.Servers.Count == 0
                || network.Ntp.Servers.Any(s => string.IsNullOrWhiteSpace(s) || s.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))))
            {
                error("network.ntp.servers", "Informe ao menos um servidor NTP válido.");
            }
        }
    }

    private static void CheckFfu(
        WinPeFfuConfig? ffu,
        Action<string, string> error,
        Action<string, string> warn)
    {
        if (ffu is null)
        {
            error("ffu.missing", "A seção 'ffu' é obrigatória.");
            return;
        }

        if (!Enum.IsDefined(ffu.Compress))
            error("ffu.compress", "Modo de compressão do FFU inválido.");

        if (ffu.SplitSizeMb is { } splitSize)
        {
            if (splitSize < 1)
                error("ffu.splitSizeMb", "O tamanho de divisão do FFU deve ser maior ou igual a 1 MB.");

            if (ffu.Compress != WinPeFfuCompression.None)
                error("ffu.splitRequiresUncompressed", "Dividir o backup FFU (splitSizeMb) exige 'compress' igual a 'None'.");
        }

        if (ffu.Destination is null)
        {
            error("ffu.destination.missing", "A seção 'ffu.destination' é obrigatória.");
            return;
        }

        if (!Enum.IsDefined(ffu.Destination.Mode))
            error("ffu.destination.mode", "Modo de destino do FFU inválido.");

        if (!string.IsNullOrEmpty(ffu.Destination.RelativePath) && !IsSafeRelativePath(ffu.Destination.RelativePath))
            error("ffu.destination.relativePath", $"Caminho relativo inseguro no destino do FFU: '{ffu.Destination.RelativePath}'.");

        if (!string.IsNullOrEmpty(ffu.Destination.UncPath) && !IsSafeUncPath(ffu.Destination.UncPath))
            error("ffu.destination.uncPath", $"Caminho UNC inválido no destino do FFU: '{ffu.Destination.UncPath}'.");

        if (!ffu.Enabled)
            return;

        if (ffu.Destination.Mode == WinPeFfuDestinationMode.ExternalDrive
            && string.IsNullOrWhiteSpace(ffu.Destination.RelativePath))
        {
            error("ffu.destination.relativePath.required", "Informe o caminho relativo de destino do backup FFU na unidade externa.");
        }
        else if (ffu.Destination.Mode == WinPeFfuDestinationMode.NetworkShare)
        {
            if (string.IsNullOrWhiteSpace(ffu.Destination.UncPath))
                error("ffu.destination.uncPath.required", "Informe o caminho UNC de destino do backup FFU.");

            if (!string.IsNullOrEmpty(ffu.Destination.Password))
                warn("ffu.destination.plainTextPassword", "A senha do compartilhamento SMB do FFU fica gravada em texto claro na mídia, pois o WinPE não decifra DPAPI.");
        }
    }

    private static void CheckMediaPaths(WinPeAutonomousConfig config, Action<string, string> error)
    {
        if (config.AnswerFile is null)
        {
            error("answerFile.missing", "A seção 'answerFile' é obrigatória.");
        }
        else
        {
            if (!Enum.IsDefined(config.AnswerFile.Mode))
                error("answerFile.mode", "Modo do arquivo de resposta inválido.");

            if (config.AnswerFile.Mode != WinPeAnswerFileMode.None
                && string.IsNullOrWhiteSpace(config.AnswerFile.RelativePath))
                error("answerFile.relativePath.required", "Informe o caminho relativo do arquivo de resposta.");

            if (!string.IsNullOrEmpty(config.AnswerFile.RelativePath) && !IsSafeRelativePath(config.AnswerFile.RelativePath))
                error("answerFile.relativePath", $"Caminho relativo inseguro para 'answerFile': '{config.AnswerFile.RelativePath}'.");

            if (!string.IsNullOrEmpty(config.AnswerFile.Sha256) && !IsSha256(config.AnswerFile.Sha256))
                error("answerFile.sha256", "O SHA-256 de 'answerFile' deve ter 64 caracteres hexadecimais.");
        }

        if (config.Drivers is null)
            error("drivers.missing", "A seção 'drivers' é obrigatória.");
        else if (!string.IsNullOrEmpty(config.Drivers.RelativePath) && !IsSafeRelativePath(config.Drivers.RelativePath))
            error("drivers.relativePath", $"Caminho relativo inseguro para 'drivers': '{config.Drivers.RelativePath}'.");

        if (config.Packages is null)
            error("packages.missing", "A seção 'packages' é obrigatória.");
        else if (!string.IsNullOrEmpty(config.Packages.MsuRelativePath) && !IsSafeRelativePath(config.Packages.MsuRelativePath))
            error("packages.msuRelativePath", $"Caminho relativo inseguro para 'packages': '{config.Packages.MsuRelativePath}'.");

        if (config.Oem is null)
        {
            error("oem.missing", "A seção 'oem' é obrigatória.");
        }
        else
        {
            if (config.Oem.Enabled && string.IsNullOrWhiteSpace(config.Oem.RelativePath))
                error("oem.relativePath.required", "Informe o caminho relativo da pasta '$OEM$'.");

            if (!string.IsNullOrEmpty(config.Oem.RelativePath) && !IsSafeRelativePath(config.Oem.RelativePath))
                error("oem.relativePath", $"Caminho relativo inseguro para 'oem': '{config.Oem.RelativePath}'.");
        }

        if (config.Bootstrap is null)
            error("bootstrap.missing", "A seção 'bootstrap' é obrigatória.");
    }

    private static void CheckSafety(
        WinPeSafetyConfig? safety,
        Action<string, string> error,
        Action<string, string> warn)
    {
        if (safety is null)
        {
            error("safety.missing", "A seção 'safety' é obrigatória.");
            return;
        }

        if (safety.CountdownSeconds is < 0 or > 120)
            error("safety.countdownSeconds", "A contagem regressiva deve estar entre 0 e 120 segundos.");
        else if (safety.CountdownSeconds == 0)
            warn("safety.countdownDisabled", "A contagem regressiva antes da formatação está desativada.");

        if (!safety.BlockRepeatInstall)
            warn("safety.repeatInstallAllowed", "O bloqueio de reinstalação repetida está desativado.");
    }

    private static void CheckBehavior(WinPeBehaviorConfig? behavior, Action<string, string> error)
    {
        if (behavior is null)
        {
            error("behavior.missing", "A seção 'behavior' é obrigatória.");
            return;
        }

        if (!Enum.IsDefined(behavior.PostInstallAction))
            error("behavior.postInstallAction", "Ação pós-instalação inválida.");

        if (!Enum.IsDefined(behavior.OpenShellOnFatalError))
            error("behavior.openShellOnFatalError", "Opção de shell em erro fatal inválida.");

        if (behavior.RebootCountdownSeconds is < 0 or > 60)
            error("behavior.rebootCountdownSeconds", "A contagem regressiva para reinício deve estar entre 0 e 60 segundos.");
    }

    private static void CheckWinPeBuild(WinPeImageBuildConfig? winpe, Action<string, string> error)
    {
        if (winpe is null)
        {
            error("winpe.missing", "A seção 'winpe' é obrigatória.");
            return;
        }

        if (!Enum.IsDefined(winpe.ProfilePreset))
            error("winpe.profilePreset", "Perfil de imagem WinPE inválido.");

        if (!Enum.IsDefined(winpe.OutputTarget))
            error("winpe.outputTarget", "Destino de saída da mídia WinPE inválido.");

        if (winpe.ScratchSpaceMb is not (32 or 64 or 128 or 256 or 512))
            error("winpe.scratchSpaceMb", "O scratch space deve ser 32, 64, 128, 256 ou 512 MB.");

        if (winpe.OptionalComponents is null)
        {
            error("winpe.optionalComponents", "A lista 'winpe.optionalComponents' é obrigatória.");
            return;
        }

        var resolution = WinPeOptionalComponentsCatalog.ResolveInstallOrder(winpe.OptionalComponents);
        if (!resolution.IsSuccess)
            error("winpe.optionalComponents.invalid", resolution.Message ?? "Lista de componentes opcionais inválida.");
    }

    private static bool IsSafeRelativePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Trim() != path)
            return false;

        if (path.Any(char.IsControl)
            || path.AsSpan().ContainsAny(InvalidRelativePathChars)
            || path.StartsWith('/')
            || path.StartsWith('\\')
            || Path.IsPathRooted(path))
        {
            return false;
        }

        var segments = path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return false;

        foreach (var segment in segments)
        {
            if (segment is "." or ".." || segment.EndsWith('.') || segment.EndsWith(' '))
                return false;
        }

        return true;
    }

    private static bool IsSafeImageFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim() != name)
            return false;

        if (name is "." or ".."
            || name.IndexOfAny(['/', '\\', ':']) >= 0
            || name.AsSpan().ContainsAny(InvalidFileNameChars)
            || name.EndsWith('.')
            || name.EndsWith(' '))
        {
            return false;
        }

        return name.Length > 4
            && (name.EndsWith(".wim", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".esd", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".swm", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsSafeUncPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Trim() != path || path.Length < 5)
            return false;

        if (!path.StartsWith(@"\\", StringComparison.Ordinal)
            || path[2] is '?' or '.' or '\\' or '/'
            || path.Any(char.IsControl))
        {
            return false;
        }

        var segments = path[2..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2)
            return false;

        if (segments[0].Any(char.IsWhiteSpace))
            return false;

        foreach (var segment in segments)
        {
            if (segment is "." or ".."
                || segment.AsSpan().ContainsAny(InvalidUncSegmentChars)
                || segment.EndsWith('.')
                || segment.EndsWith(' '))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidVolumeLabelPrefix(string label) =>
        label.Length <= 28
        && label.Trim() == label
        && !label.Any(char.IsControl)
        && !label.AsSpan().ContainsAny(InvalidVolumeLabelChars);

    private static bool IsAbsoluteSchemeUri(string? value, bool allowHttp)
    {
        if (string.IsNullOrWhiteSpace(value) || !Uri.TryCreate(value, UriKind.Absolute, out var uri))
            return false;

        return uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || (allowHttp && uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsSha256(string value) =>
        value.Length == 64 && value.All(char.IsAsciiHexDigit);
}
