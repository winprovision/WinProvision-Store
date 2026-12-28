using System.Text;
using System.Text.Json;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Security;
using WinProvision.Contracts.WinPe;

namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>
/// Gera o arquivo de resposta (<c>autounattend.xml</c>) para o WinPE autônomo a partir do plano salvo
/// do Provisionamento, omitindo a etapa <c>windowsPE</c> de disco (pois o <c>winpe-agent.exe</c> particiona
/// o disco e aplica a imagem) e devolvendo erro claro quando o plano exige recursos incompatíveis.
/// </summary>
public sealed class WinPeProvisioningAnswerFileService : IWinPeProvisioningAnswerFileService
{
    private readonly string _savedPlanPath;
    private readonly IDataProtector _protector;
    private readonly Func<string, bool> _fileExists;
    private readonly Func<string, long> _fileLength;
    private readonly Func<string, byte[]> _readAllBytes;

    public WinPeProvisioningAnswerFileService(
        string savedPlanPath,
        IDataProtector protector,
        Func<string, bool>? fileExists = null,
        Func<string, long>? fileLength = null,
        Func<string, byte[]>? readAllBytes = null)
    {
        if (string.IsNullOrWhiteSpace(savedPlanPath))
            throw new ArgumentException("Informe o caminho do plano salvo do Provisionamento.", nameof(savedPlanPath));

        _savedPlanPath = savedPlanPath;
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        _fileExists = fileExists ?? File.Exists;
        _fileLength = fileLength ?? (p => new FileInfo(p).Length);
        _readAllBytes = readAllBytes ?? File.ReadAllBytes;
    }

    public Task<OperationResult<byte[]>> BuildFromSavedPlanAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!_fileExists(_savedPlanPath))
        {
            return Task.FromResult(OperationResults.Fail<byte[]>(
                OperationErrorCode.PackageNotFound,
                "Nenhum plano salvo do Provisionamento foi encontrado. Configure e salve o arquivo de resposta em Provisionamento antes de gerar a mídia."));
        }

        try
        {
            if (_fileLength(_savedPlanPath) > UnattendXmlImporter.MaximumBytes)
            {
                return Task.FromResult(OperationResults.Fail<byte[]>(
                    OperationErrorCode.InvalidArgument,
                    "O arquivo de plano salvo do Provisionamento excede o limite de 5 MB."));
            }

            var cipher = _readAllBytes(_savedPlanPath);
            var unprotected = _protector.Unprotect(cipher);
            if (!unprotected.IsSuccess || unprotected.Value is null)
            {
                return Task.FromResult(OperationResults.Fail<byte[]>(
                    unprotected.ErrorCode == OperationErrorCode.None ? OperationErrorCode.Unknown : unprotected.ErrorCode,
                    unprotected.Message ?? "Não foi possível decifrar o plano salvo do Provisionamento."));
            }

            var json = Encoding.UTF8.GetString(unprotected.Value);
            return Task.FromResult(BuildFromPlanJson(json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(OperationResults.Fail<byte[]>(
                OperationErrorCode.Unknown,
                $"Não foi possível ler o plano salvo do Provisionamento: {ex.Message}"));
        }
    }

    public OperationResult<byte[]> BuildFromPlanJson(string planJson)
    {
        if (string.IsNullOrWhiteSpace(planJson))
            return OperationResults.Fail<byte[]>(OperationErrorCode.InvalidArgument, "O JSON do plano do Provisionamento está vazio.");

        UnattendPlan? plan;
        try
        {
            plan = UnattendPlanStore.FromJson(planJson);
        }
        catch (JsonException ex)
        {
            return OperationResults.Fail<byte[]>(
                OperationErrorCode.InvalidArgument,
                $"O plano salvo do Provisionamento contém JSON inválido: {ex.Message}");
        }

        if (plan is null)
            return OperationResults.Fail<byte[]>(OperationErrorCode.InvalidArgument, "O conteúdo informado não é um plano do Provisionamento válido.");

        return BuildFromPlan(plan);
    }

    /// <summary>
    /// Valida a compatibilidade do plano com o WinPE autônomo e gera o XML sem a passagem <c>windowsPE</c> de disco.
    /// </summary>
    public static OperationResult<byte[]> BuildFromPlan(UnattendPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        // 1. Verificar incompatibilidades explícitas com o WinPE autônomo.
        if (plan.DiskAndPe.PeMode == UnattendPeMode.CustomScript)
        {
            return OperationResults.Fail<byte[]>(
                OperationErrorCode.InvalidArgument,
                "Plano incompatível com o WinPE autônomo: o plano usa um script WinPE personalizado (CustomScript), mas no modo autônomo o winpe-agent.exe controla a etapa WinPE.");
        }

        if (!string.IsNullOrWhiteSpace(plan.DiskAndPe.CustomDiskpartScript))
        {
            return OperationResults.Fail<byte[]>(
                OperationErrorCode.InvalidArgument,
                "Plano incompatível com o WinPE autônomo: o plano define um script diskpart personalizado, mas no modo autônomo o winpe-agent.exe particiona o disco.");
        }

        if (plan.AppsAndScripts.ExtraComponents.Any(c =>
            string.Equals(c.Pass, "windowsPE", StringComparison.OrdinalIgnoreCase)))
        {
            return OperationResults.Fail<byte[]>(
                OperationErrorCode.InvalidArgument,
                "Plano incompatível com o WinPE autônomo: o plano contém componentes extras na passagem 'windowsPE'. Remova os componentes extras de 'windowsPE' ou use um arquivo de resposta importado.");
        }

        // 2. Neutraliza a seção de disco do windowsPE para validar e gerar apenas specialize + oobeSystem + Extensions.
        // A mídia sempre leva o app e o perfil: o primeiro logon precisa aplicá-lo.
        var autonomousPlan = UnattendFirstLogonBuilder.WithProfile(plan) with
        {
            DiskAndPe = new UnattendDiskSection
            {
                PeMode = UnattendPeMode.Interactive,
            },
        };

        var validation = UnattendValidator.Validate(autonomousPlan);
        if (!validation.IsValid)
        {
            var summary = string.Join("; ", validation.Errors.Select(e => e.Message));
            return OperationResults.Fail<byte[]>(
                OperationErrorCode.InvalidArgument,
                $"O plano do Provisionamento contém erros de validação: {summary}");
        }

        try
        {
            var bytes = UnattendXmlBuilder.BuildBytes(
                autonomousPlan,
                new UnattendWinPeBuildOptions(OmitWindowsPePass: true));
            return OperationResults.Ok(bytes);
        }
        catch (UnattendException ex)
        {
            return OperationResults.Fail<byte[]>(OperationErrorCode.InvalidArgument, ex.Message);
        }
    }
}
