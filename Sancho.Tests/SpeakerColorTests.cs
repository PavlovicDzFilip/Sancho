using Sancho.Console;
using Sancho.Console.Orchestration;
using Sancho.Console.Transcription;
using Xunit;

namespace Sancho.Tests;

public class SpeakerColorTests
{
    [Fact]
    public void LocalSpeakerUsesLightGreen()
    {
        Assert.Same(Display.HistoryColor.User, Orchestrator.ColorFor(Speaker.Me));
    }

    [Fact]
    public void OtherParticipantsUseLightCyan()
    {
        Assert.Same(Display.HistoryColor.Others, Orchestrator.ColorFor(Speaker.Others));
    }
}
