using Sancho.Console.Orchestration;
using Xunit;

namespace Sancho.Tests;

public class HoldSuppressorTests
{
    [Fact]
    public void HeldKeyProducesExactlyOneAcceptedPress()
    {
        var suppressor = new HoldSuppressor();
        var accepted = 0;
        // Auto-repeat every 33 ms for five seconds — a held key.
        for (long now = 0; now <= 5000; now += 33)
        {
            if (suppressor.OnF2(now))
                accepted++;
        }

        Assert.Equal(1, accepted);
    }

    [Fact]
    public void FreshPressAfterTheQuietWindowIsAccepted()
    {
        var suppressor = new HoldSuppressor();
        Assert.True(suppressor.OnF2(0));
        Assert.True(suppressor.OnF2(HoldSuppressor.QuietWindowMs));
    }

    [Fact]
    public void PressInsideTheQuietWindowIsRejectedAndRefreshesTheWindow()
    {
        var suppressor = new HoldSuppressor();
        Assert.True(suppressor.OnF2(0));
        Assert.False(suppressor.OnF2(HoldSuppressor.QuietWindowMs - 1));
        // The rejected event still refreshed the timestamp, so the window restarts.
        Assert.False(suppressor.OnF2(HoldSuppressor.QuietWindowMs));
        Assert.True(suppressor.OnF2(HoldSuppressor.QuietWindowMs * 2));
    }

    [Fact]
    public void ReleaseThenFreshPressAfterTheWindowToggles()
    {
        var suppressor = new HoldSuppressor();
        Assert.True(suppressor.OnF2(0));
        Assert.False(suppressor.OnF2(500));
        Assert.True(suppressor.OnF2(1600));
    }
}
