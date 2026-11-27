using Sancho.Console;
using Xunit;

namespace Sancho.Tests;

public class InputPauseGateTests
{
    [Fact]
    public void StartsRunning()
    {
        var gate = new InputPauseGate();
        Assert.False(gate.IsPaused);
    }

    [Fact]
    public void ToggleReturnsAndExposesTheNewState()
    {
        var gate = new InputPauseGate();
        Assert.True(gate.Toggle());
        Assert.True(gate.IsPaused);
        Assert.False(gate.Toggle());
        Assert.False(gate.IsPaused);
    }

    [Fact]
    public void RepeatedCyclesAlternate()
    {
        var gate = new InputPauseGate();
        for (var i = 0; i < 5; i++)
        {
            Assert.True(gate.Toggle());
            Assert.True(gate.IsPaused);
            Assert.False(gate.Toggle());
            Assert.False(gate.IsPaused);
        }
    }
}
