using System.Text;
using System.Text.Json;
using WinProvision.Contracts.Security;
using WinProvision.Core.Security;
using WinProvision.Providers.Provisioning.Unattend;

namespace WinProvision.Gui.Features.Unattend;

/// <summary>
/// As escolhas do arquivo de resposta entre uma abertura e outra. O plano tem senhas e chave de produto: o arquivo é
/// cifrado para este usuário do Windows (DPAPI) e não entra na sincronização nem nas exportações.
/// </summary>
public sealed class UnattendPlanFile(string path, IDataProtector? protector = null, TimeSpan? delay = null)
{
    private const long MaximumBytes = 5_000_000;

    private readonly IDataProtector _protector = protector ?? new DpapiDataProtector();
    private readonly TimeSpan _delay = delay ?? TimeSpan.FromMilliseconds(500);
    private readonly Lock _gate = new();
    private UnattendPlan? _pending;
    private bool _scheduled;

    /// <summary>O plano salvo, ou nulo se não houver um legível.</summary>
    public UnattendPlan? Load()
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > MaximumBytes)
                return null;
            return _protector.Unprotect(File.ReadAllBytes(path)) is { IsSuccess: true, Value: { } plain }
                ? UnattendPlanStore.FromJson(Encoding.UTF8.GetString(plain))
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Grava em segundo plano, juntando as mudanças feitas em sequência (ex.: digitação).</summary>
    public void Save(UnattendPlan plan)
    {
        lock (_gate)
        {
            _pending = plan;
            if (_scheduled)
                return;
            _scheduled = true;
        }

        _ = Task.Run(async () =>
        {
            await Task.Delay(_delay).ConfigureAwait(false);
            Flush();
        });
    }

    /// <summary>Grava já o que estiver pendente; chamado também ao fechar o app.</summary>
    public void Flush()
    {
        lock (_gate)
        {
            _scheduled = false;
            if (_pending is not { } plan)
                return;
            _pending = null;
            try
            {
                if (_protector.Protect(Encoding.UTF8.GetBytes(UnattendPlanStore.ToFullJson(plan))) is not { IsSuccess: true, Value: { } cipher })
                    return;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path + ".partial", cipher);
                File.Move(path + ".partial", path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // As escolhas continuam na tela; a próxima mudança tenta gravar de novo.
            }
        }
    }
}
