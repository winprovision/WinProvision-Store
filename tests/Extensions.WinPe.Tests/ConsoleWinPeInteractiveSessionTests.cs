using System.Text;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Extensions.WinPe.Agent;
using WinProvision.Extensions.WinPe.Disk;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class ConsoleWinPeInteractiveSessionTests
{
    private const long GiB = WinPeDiskSelector.BytesPerGiB;

    private sealed class FakeWinPeConsole : IWinPeConsole
    {
        private readonly Queue<ConsoleKeyInfo> _keys = new();
        private readonly StringBuilder _output = new();

        public bool IsInputRedirected { get; set; }
        public bool KeyAvailable => _keys.Count > 0;
        public string Output => _output.ToString();

        public void EnqueueText(string text)
        {
            foreach (var ch in text)
                _keys.Enqueue(new ConsoleKeyInfo(ch, ToConsoleKey(ch), char.IsUpper(ch), false, false));
        }

        public void EnqueueLine(string text)
        {
            EnqueueText(text);
            EnqueueKey(ConsoleKey.Enter, '\r');
        }

        public void EnqueueKey(ConsoleKey key, char keyChar = '\0') =>
            _keys.Enqueue(new ConsoleKeyInfo(keyChar, key, false, false, false));

        public void WriteLine(string message) => _output.AppendLine(message);
        public void Write(string message) => _output.Append(message);

        public ConsoleKeyInfo ReadKey(bool intercept)
        {
            if (_keys.Count == 0)
                throw new InvalidOperationException("Nenhuma tecla enfileirada no console falso.");

            return _keys.Dequeue();
        }

        private static ConsoleKey ToConsoleKey(char ch) => ch switch
        {
            >= '0' and <= '9' => ConsoleKey.D0 + (ch - '0'),
            >= 'a' and <= 'z' => ConsoleKey.A + (ch - 'a'),
            >= 'A' and <= 'Z' => ConsoleKey.A + (ch - 'A'),
            ' ' => ConsoleKey.Spacebar,
            _ => ConsoleKey.NoName,
        };
    }

    private static WinPeDiskInfo MakeDisk(
        int number,
        WinPeStorageBusType busType = WinPeStorageBusType.Nvme,
        bool? seekPenalty = false,
        long sizeGb = 256,
        int partitions = 2,
        string? model = null,
        string? serial = null) =>
        new(
            DiskNumber: number,
            Model: model ?? $"Disk-{number}",
            SerialNumber: serial ?? $"SER-{number}",
            SizeBytes: sizeGb * GiB,
            BusType: busType,
            IsRemovableMedia: busType == WinPeStorageBusType.Usb,
            IncursSeekPenalty: seekPenalty,
            TrimEnabled: seekPenalty == false ? true : null,
            IsReadOnly: false,
            IsOffline: false,
            PartitionStyle: WinPeDiskPartitionStyle.Gpt,
            PartitionCount: partitions,
            VolumeRoots: []);

    private static WinPePartitionPlan MakePlan(WinPeDiskInfo osDisk, IReadOnlyList<WinPeDiskInfo>? secondaryDisks = null) =>
        new(
            Strategy: WinPePartitionStrategyResolved.LocalMedia,
            OsDisk: osDisk,
            SecondaryDisks: secondaryDisks ?? [],
            ResolvedLayout: WinPePartitionLayout.Gpt,
            RequiredStageMb: 0,
            Steps: [],
            Warnings: []);

    [Fact]
    public async Task AskEditionAcceptsEmptyEnterAsDefaultAndIncludesCustomDefaultInList()
    {
        var console = new FakeWinPeConsole();
        console.EnqueueLine(string.Empty);

        var session = new ConsoleWinPeInteractiveSession(console);
        var result = await session.AskEditionAsync("Enterprise");

        Assert.True(result.IsSuccess);
        Assert.Equal("Enterprise", result.Value);
        Assert.Contains("Enterprise [padrão]", console.Output);
        Assert.Contains("Core (Home)", console.Output);
        Assert.Contains("Professional (Pro)", console.Output);
    }

    [Fact]
    public async Task AskEditionRetriesOnInvalidInputAndHandlesBackspace()
    {
        var console = new FakeWinPeConsole();
        console.EnqueueLine("99");
        console.EnqueueText("2");
        console.EnqueueKey(ConsoleKey.Backspace, '\b');
        console.EnqueueLine("3");

        var session = new ConsoleWinPeInteractiveSession(console);
        var result = await session.AskEditionAsync("Core");

        Assert.True(result.IsSuccess);
        Assert.Equal("Professional", result.Value);
        Assert.Contains("Opção inválida", console.Output);
        Assert.Contains("\b \b", console.Output);
    }

    [Fact]
    public async Task AskDiskRejectsProtectedDiskAndEmptyEnterThenAcceptsSelectableDisk()
    {
        var protectedDisk = MakeDisk(0, WinPeStorageBusType.Usb, seekPenalty: null, sizeGb: 32, model: "Pendrive WinPE", serial: "USB-1");
        var osDisk = MakeDisk(1, WinPeStorageBusType.Nvme, seekPenalty: false, sizeGb: 512, partitions: 3, model: "NVMe OS", serial: "NVME-1");
        var question = new WinPeDiskQuestion(
            [
                new WinPeDiskOption(protectedDisk, Selectable: false, BlockedReason: "Mídia de instalação WinPE"),
                new WinPeDiskOption(osDisk, Selectable: true),
            ],
            WinPeWipeScope.AllSsd);

        var console = new FakeWinPeConsole();
        console.EnqueueLine(string.Empty); // Enter vazio não pode escolher disco
        console.EnqueueLine("0");          // Disco protegido deve ser recusado
        console.EnqueueLine("1");          // Disco selecionável aceito
        console.EnqueueLine(string.Empty); // Enter vazio aceita escopo padrão

        var session = new ConsoleWinPeInteractiveSession(console);
        var result = await session.AskDiskAsync(question);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value);
        Assert.Equal(1, result.Value!.OsDiskNumber);
        Assert.Equal(WinPeWipeScope.AllSsd, result.Value.WipeScope);
        Assert.Contains("[INDISPONÍVEL: Mídia de instalação WinPE]", console.Output);
        Assert.Contains("Não há disco padrão", console.Output);
        Assert.Contains("não pode ser escolhido", console.Output, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ConfirmEraseAcceptsExactUppercaseApagar()
    {
        var osDisk = MakeDisk(0, model: "NVMe OS", serial: "OS-1");
        var secondary = MakeDisk(1, WinPeStorageBusType.Sata, seekPenalty: true, sizeGb: 1000, model: "HDD Dados", serial: "HD-1");
        var plan = MakePlan(osDisk, [secondary]);

        var console = new FakeWinPeConsole();
        console.EnqueueLine("APAGAR");

        var session = new ConsoleWinPeInteractiveSession(console);
        var result = await session.ConfirmEraseAsync(plan);

        Assert.True(result.IsSuccess);
        Assert.Contains("NVMe OS", console.Output);
        Assert.Contains("HDD Dados", console.Output);
    }

    [Theory]
    [InlineData("apagar")]
    [InlineData("APAGAR ")]
    [InlineData("SIM")]
    [InlineData("")]
    public async Task ConfirmEraseCancelsImmediatelyOnWrongText(string typed)
    {
        var plan = MakePlan(MakeDisk(0));
        var console = new FakeWinPeConsole();
        console.EnqueueLine(typed);

        var session = new ConsoleWinPeInteractiveSession(console);
        var result = await session.ConfirmEraseAsync(plan);

        Assert.Equal(OperationStatus.Cancelled, result.Status);
        Assert.Equal(OperationErrorCode.Cancelled, result.ErrorCode);
    }

    [Fact]
    public async Task DiskAndReviewAcceptBackAndRefresh()
    {
        var osDisk = MakeDisk(0);
        var question = new WinPeDiskQuestion(
            [new WinPeDiskOption(osDisk, Selectable: true)], WinPeWipeScope.OsDiskOnly, CanGoBack: true);
        var console = new FakeWinPeConsole();
        console.EnqueueLine("a");
        console.EnqueueLine("v");
        console.EnqueueLine("V");
        var session = new ConsoleWinPeInteractiveSession(console);

        Assert.Equal(WinPeDiskAction.Refresh, (await session.AskDiskAsync(question)).Value!.Action);
        Assert.Equal(WinPeDiskAction.Back, (await session.AskDiskAsync(question)).Value!.Action);
        Assert.Equal(WinPeConfirmChoice.Back, (await session.ConfirmEraseAsync(MakePlan(osDisk))).Value);
    }

    [Fact]
    public async Task EscapeCancelsAllInteractivePrompts()
    {
        var osDisk = MakeDisk(0);
        var question = new WinPeDiskQuestion([new WinPeDiskOption(osDisk, Selectable: true)], WinPeWipeScope.OsDiskOnly);
        var plan = MakePlan(osDisk);

        var editionConsole = new FakeWinPeConsole();
        editionConsole.EnqueueKey(ConsoleKey.Escape);
        var editionResult = await new ConsoleWinPeInteractiveSession(editionConsole).AskEditionAsync("Professional");
        Assert.Equal(OperationStatus.Cancelled, editionResult.Status);

        var diskConsole = new FakeWinPeConsole();
        diskConsole.EnqueueKey(ConsoleKey.Escape);
        var diskResult = await new ConsoleWinPeInteractiveSession(diskConsole).AskDiskAsync(question);
        Assert.Equal(OperationStatus.Cancelled, diskResult.Status);

        var confirmConsole = new FakeWinPeConsole();
        confirmConsole.EnqueueKey(ConsoleKey.Escape);
        var confirmResult = await new ConsoleWinPeInteractiveSession(confirmConsole).ConfirmEraseAsync(plan);
        Assert.Equal(OperationStatus.Cancelled, confirmResult.Status);
    }

    [Fact]
    public async Task RedirectedInputFailsWithoutProceeding()
    {
        var osDisk = MakeDisk(0);
        var question = new WinPeDiskQuestion([new WinPeDiskOption(osDisk, Selectable: true)], WinPeWipeScope.OsDiskOnly);
        var plan = MakePlan(osDisk);

        var console = new FakeWinPeConsole { IsInputRedirected = true };
        var session = new ConsoleWinPeInteractiveSession(console);

        var editionResult = await session.AskEditionAsync("Professional");
        Assert.Equal(OperationStatus.Failed, editionResult.Status);
        Assert.Equal(OperationErrorCode.SessionNotInteractive, editionResult.ErrorCode);

        var diskResult = await session.AskDiskAsync(question);
        Assert.Equal(OperationStatus.Failed, diskResult.Status);
        Assert.Equal(OperationErrorCode.SessionNotInteractive, diskResult.ErrorCode);

        var confirmResult = await session.ConfirmEraseAsync(plan);
        Assert.Equal(OperationStatus.Failed, confirmResult.Status);
        Assert.Equal(OperationErrorCode.SessionNotInteractive, confirmResult.ErrorCode);
    }
}
