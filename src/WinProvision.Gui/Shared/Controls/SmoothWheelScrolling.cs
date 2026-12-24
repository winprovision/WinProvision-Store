using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace WinProvision.Gui.Shared.Controls;

/// <summary>
/// Rolagem pela roda mais rápida e fluida em todas as janelas. O evento original é trocado por
/// vários eventos menores, um por quadro: quem rola continua sendo o próprio controle
/// (ScrollViewer, lista ou DataGrid, que não tem ScrollViewer), com o encadeamento nativo.
/// </summary>
public static class SmoothWheelScrolling
{
    /// <summary>Multiplicador sobre os 50 px por clique da roda que o Avalonia usa.</summary>
    public const double Speed = 2.4;

    private const double TimeConstantMs = 55;
    private const double Epsilon = 0.05;

    private static readonly Dictionary<TopLevel, Glide> Glides = [];
    private static bool _enabled;
    private static bool _replaying;

    public static void Enable()
    {
        if (_enabled)
            return;

        _enabled = true;
        InputElement.PointerWheelChangedEvent.AddClassHandler<TopLevel>(OnWheel, RoutingStrategies.Tunnel);
    }

    /// <summary>Parte do que falta rolar que cabe em um quadro (desaceleração exponencial).</summary>
    public static Vector Step(Vector remaining, double elapsedMs) =>
        remaining.Length <= Epsilon
            ? remaining
            : remaining * (1 - Math.Exp(-Math.Max(elapsedMs, 1) / TimeConstantMs));

    private static void OnWheel(TopLevel top, PointerWheelEventArgs e)
    {
        if (_replaying || e.Handled || e.Source is not Visual source || UsesWheelForValue(source))
            return;

        e.Handled = true;
        if (!Glides.TryGetValue(top, out var glide))
        {
            Glides[top] = glide = new Glide(top);
            top.Closed += (_, _) => Glides.Remove(top);
        }

        glide.Add(e);
    }

    /// <summary>Campos em que a roda muda o valor: ficam com um passo por clique.</summary>
    private static bool UsesWheelForValue(Visual source) =>
        source.GetSelfAndVisualAncestors().Any(visual =>
            visual is ButtonSpinner || visual is ComboBox { IsDropDownOpen: false, IsKeyboardFocusWithin: true });

    private sealed class Glide(TopLevel top)
    {
        private Vector _remaining;
        private Point _position;
        private IPointer _pointer = null!;
        private PointerPointProperties _properties;
        private KeyModifiers _modifiers;
        private ulong _timestamp;
        private TimeSpan? _last;
        private bool _running;

        public void Add(PointerWheelEventArgs e)
        {
            _position = e.GetPosition(top);
            _pointer = e.Pointer;
            _properties = e.GetCurrentPoint(top).Properties;
            _modifiers = e.KeyModifiers;
            _timestamp = e.Timestamp;

            var delta = e.Delta * Speed;

            // Touchpad de precisão já manda passos pequenos e contínuos: só a velocidade muda.
            if (Math.Abs(e.Delta.X) < 1 && Math.Abs(e.Delta.Y) < 1)
            {
                _remaining = default;
                Raise(delta);
                return;
            }

            // Inverter o sentido descarta a sobra, para responder na hora.
            _remaining = Vector.Dot(_remaining, delta) < 0 ? delta : _remaining + delta;
            if (_running)
                return;

            _running = true;
            _last = null;
            top.RequestAnimationFrame(Frame);
        }

        private void Frame(TimeSpan now)
        {
            var step = Step(_remaining, _last is { } last ? (now - last).TotalMilliseconds : 16);
            _last = now;
            _remaining -= step;

            // Ninguém rolou (chegou ao fim): a sobra não fica acumulada.
            if (step != default && !Raise(step))
                _remaining = default;

            if (_remaining.Length > 0.001)
                top.RequestAnimationFrame(Frame);
            else
                _running = false;
        }

        private bool Raise(Vector delta)
        {
            // O alvo é o que está sob o ponteiro agora: linhas virtualizadas são recicladas ao rolar.
            if (top.InputHitTest(_position) is not Interactive target)
                return false;

            var args = new PointerWheelEventArgs(target, _pointer, top, _position, _timestamp, _properties, _modifiers, delta);
            _replaying = true;
            try
            {
                target.RaiseEvent(args);
            }
            finally
            {
                _replaying = false;
            }

            return args.Handled;
        }
    }
}
