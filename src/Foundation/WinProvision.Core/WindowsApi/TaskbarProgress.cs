using System.Runtime.InteropServices;

namespace WinProvision.Core.WindowsApi;

/// <summary>Estados da barra no ícone da barra de tarefas (TBPFLAG do Windows).</summary>
public enum TaskbarProgressState
{
    None = 0,
    Indeterminate = 1,
    Normal = 2,
    Error = 4
}

/// <summary>
/// Progresso no ícone do app pela <c>ITaskbarList3</c>, chamada direto pela vtable (compatível com NativeAOT).
/// Use sempre na thread da janela. Falhas são ignoradas: a barra é só um enfeite informativo.
/// </summary>
public sealed unsafe partial class TaskbarProgress
{
    private const uint InProcessServer = 1;
    private static readonly Guid TaskbarListClass = new("56FDF344-FD6D-11d0-958A-006097C9A090");
    private static readonly Guid TaskbarList3Interface = new("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEFAF");

    private nint _instance;

    /// <returns>Verdadeiro quando o Windows aceitou o estado.</returns>
    public bool Set(nint window, TaskbarProgressState state, int percentage)
    {
        if (window == 0 || !EnsureCreated())
            return false;

        var table = *(void***)_instance;
        var result = ((delegate* unmanaged[Stdcall]<nint, nint, int, int>)table[10])(_instance, window, (int)state);
        if (state is TaskbarProgressState.Normal or TaskbarProgressState.Error)
            result = ((delegate* unmanaged[Stdcall]<nint, nint, ulong, ulong, int>)table[9])(
                _instance, window, (ulong)Math.Clamp(percentage, 0, 100), 100);
        return result >= 0;
    }

    private bool EnsureCreated()
    {
        if (_instance != 0)
            return true;

        var clsid = TaskbarListClass;
        var iid = TaskbarList3Interface;
        if (CoCreateInstance(&clsid, 0, InProcessServer, &iid, out var instance) < 0)
            return false;

        var table = *(void***)instance;
        // HrInit precisa vir antes de qualquer outra chamada.
        if (((delegate* unmanaged[Stdcall]<nint, int>)table[3])(instance) < 0)
        {
            Marshal.Release(instance);
            return false;
        }

        _instance = instance;
        return true;
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(Guid* clsid, nint outer, uint context, Guid* iid, out nint instance);
}
