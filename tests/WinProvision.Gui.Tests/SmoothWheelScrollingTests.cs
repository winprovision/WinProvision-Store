using Avalonia;
using Xunit;
using WinProvision.Gui.Shared.Controls;

namespace WinProvision.Gui.Tests;

public sealed class SmoothWheelScrollingTests
{
    [Fact]
    public void Glide_converges_to_the_whole_delta_in_a_few_frames()
    {
        var remaining = new Vector(0, -SmoothWheelScrolling.Speed);
        var travelled = 0d;
        var frames = 0;
        while (remaining.Length > 0.001 && frames < 100)
        {
            var step = SmoothWheelScrolling.Step(remaining, 16);
            Assert.True(step.Y <= 0 && step.Length <= remaining.Length);
            remaining -= step;
            travelled += step.Y;
            frames++;
        }

        Assert.Equal(-SmoothWheelScrolling.Speed, travelled, 2);
        Assert.InRange(frames, 5, 30);
    }
}
