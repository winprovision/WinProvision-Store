using WinProvision.Contracts.Operations;

namespace WinProvision.Contracts.WinPe;

/// <summary>Destino ISO para geração da mídia WinPE autônoma.</summary>
public sealed record WinPeIsoTarget
{
    public string OutputIsoPath { get; set; } = string.Empty;
    public bool BootWithoutPrompt { get; set; }
}

/// <summary>Destino USB de duas partições (FAT32 + NTFS) para geração da mídia WinPE autônoma.</summary>
public sealed record WinPeUsbTarget
{
    public int DiskNumber { get; set; }
    public string? ExpectedModel { get; set; }
    public string? ExpectedSerial { get; set; }
    public long ExpectedSizeBytes { get; set; }
    public bool ConfirmErase { get; set; }
    public bool AllowLargeDisk { get; set; }
}

/// <summary>Destino pasta para geração da mídia WinPE autônoma.</summary>
public sealed record WinPeFolderTarget
{
    public string OutputDirectory { get; set; } = string.Empty;
}

/// <summary>
/// Pedido completo de geração de mídia WinPE autônoma (construção do <c>boot.wim</c>, staging e saída em ISO, USB ou pasta).
/// </summary>
/// <remarks>Usa <c>set</c> em vez de <c>init</c> para preservar valores padrão na desserialização com source generator.</remarks>
public sealed record WinPeAutonomousMediaGenerationRequest
{
    public WinPeAutonomousConfig Config { get; set; } = new();
    public string? AnswerFileSourcePath { get; set; }
    public string? OemSourceDirectory { get; set; }
    public string? DriversSourceDirectory { get; set; }
    public string? PackagesSourceDirectory { get; set; }
    public string? BootstrapSourceDirectory { get; set; }
    /// <summary>Pasta do WinProvision em uso, levada para <c>WinProvision\</c> na mídia.</summary>
    public string? AppSourceDirectory { get; set; }
    /// <summary>Perfil aberto na tela e os arquivos que ele cita; sobrepõem o que vier das outras pastas.</summary>
    public string? ProfileSourceDirectory { get; set; }
    public string? LocalImageSourcePath { get; set; }
    public WinPeIsoTarget? Iso { get; set; }
    public WinPeUsbTarget? Usb { get; set; }
    public WinPeFolderTarget? Folder { get; set; }

    /// <summary>Nunca expõe senhas (proxy/SMB) em logs ou mensagens.</summary>
    public override string ToString() =>
        $"WinPeAutonomousMediaGenerationRequest {{ Target = {Config?.WinPe?.OutputTarget} }}";
}

/// <summary>Resultado consolidado da geração da mídia WinPE autônoma.</summary>
public sealed record WinPeAutonomousMediaGenerationResult
{
    public WinPeOutputTarget Target { get; set; }
    public string StagingDirectory { get; set; } = string.Empty;
    public string BootWimPath { get; set; } = string.Empty;
    public string ConfigPath { get; set; } = string.Empty;
    public string ManifestPath { get; set; } = string.Empty;
    public string? AnswerFilePath { get; set; }
    public string? OutputIsoPath { get; set; }
    public long? OutputIsoSizeBytes { get; set; }
    public int? UsbDiskNumber { get; set; }
    public string? UsbFat32VolumeRoot { get; set; }
    public string? UsbNtfsVolumeRoot { get; set; }
    public int? UsbBootFilesCopied { get; set; }
    public int? UsbDataFilesCopied { get; set; }
    public long? UsbTotalBytesCopied { get; set; }
    public string? OutputFolderPath { get; set; }
    public IReadOnlyList<string> Warnings { get; set; } = [];
}

/// <summary>Tipo de evento emitido pelo worker elevado <c>winprovision winpe generate</c> em JSON por linha.</summary>
public enum WinPeWorkerEventKind
{
    Ready,
    Progress,
    Result,
}

/// <summary>Envelope JSON de linha única emitido na saída padrão pelo worker elevado WinPE.</summary>
public sealed record WinPeWorkerEvent
{
    public WinPeWorkerEventKind Kind { get; set; }
    public OperationProgress? Progress { get; set; }
    public OperationStatus? Status { get; set; }
    public OperationErrorCode? ErrorCode { get; set; }
    public string? Message { get; set; }
    public int? NativeExitCode { get; set; }
    public WinPeAutonomousMediaGenerationResult? Result { get; set; }
}

/// <summary>
/// Orquestra no processo elevado a geração completa da mídia WinPE autônoma:
/// detecta o ADK, valida todas as entradas e o destino, constrói o <c>boot.wim</c>,
/// prepara o staging e gera ISO, pendrive USB ou pasta.
/// </summary>
public interface IWinPeAutonomousMediaGenerator
{
    Task<OperationResult<WinPeAutonomousMediaGenerationResult>> GenerateAsync(
        WinPeAutonomousMediaGenerationRequest request,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Cliente usado pela interface (sem elevação) para disparar a geração da mídia WinPE no worker elevado
/// <c>winprovision.exe winpe generate</c>, acompanhar progresso e cancelar com segurança.
/// </summary>
public interface IWinPeAutonomousMediaClient
{
    Task<OperationResult<WinPeAutonomousMediaGenerationResult>> GenerateAsync(
        WinPeAutonomousMediaGenerationRequest request,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Gera o XML do arquivo de resposta (<c>autounattend.xml</c>) a partir do plano salvo do Provisionamento,
/// sem etapa <c>windowsPE</c> de disco e sem <c>RunSynchronousCommand</c> na passagem <c>windowsPE</c>.
/// </summary>
public interface IWinPeProvisioningAnswerFileService
{
    /// <summary>Lê o plano salvo do Provisionamento (DPAPI) e gera o XML compatível com o WinPE autônomo.</summary>
    Task<OperationResult<byte[]>> BuildFromSavedPlanAsync(CancellationToken cancellationToken = default);

    /// <summary>Gera o XML compatível com o WinPE autônomo a partir do JSON de um plano do Provisionamento.</summary>
    OperationResult<byte[]> BuildFromPlanJson(string planJson);
}
