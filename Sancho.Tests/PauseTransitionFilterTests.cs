using Sancho.Console.Transcription;
using Xunit;

namespace Sancho.Tests;

public class PauseTransitionFilterTests
{
    [Fact]
    public void RunningChunksAreProcessed()
    {
        var filter = new PauseTransitionFilter();
        Assert.Equal(PauseChunkAction.Process, filter.Next(false));
        Assert.Equal(PauseChunkAction.Process, filter.Next(false));
    }

    [Fact]
    public void FirstPausedChunkFlushesAndDropsThenLaterChunksDrop()
    {
        var filter = new PauseTransitionFilter();
        Assert.Equal(PauseChunkAction.Process, filter.Next(false));
        Assert.Equal(PauseChunkAction.FlushAndDrop, filter.Next(true));
        Assert.Equal(PauseChunkAction.Drop, filter.Next(true));
        Assert.Equal(PauseChunkAction.Drop, filter.Next(true));
    }

    [Fact]
    public void ResumeProcessesImmediatelyAndTheNextPauseFlushesAgain()
    {
        var filter = new PauseTransitionFilter();
        Assert.Equal(PauseChunkAction.FlushAndDrop, filter.Next(true));
        Assert.Equal(PauseChunkAction.Drop, filter.Next(true));
        Assert.Equal(PauseChunkAction.Process, filter.Next(false));
        Assert.Equal(PauseChunkAction.FlushAndDrop, filter.Next(true));
    }
}
