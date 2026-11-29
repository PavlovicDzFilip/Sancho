using Sancho.Console.Orchestration;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// The pure hold: it accumulates each stream's finalized utterances and becomes
/// due only after the stream has been closed for the fixed silence with no
/// utterance open. It never removes lines it has not had committed.
/// </summary>
public class UtteranceHoldTests
{
    private static QueuedSpeech Line(string text, bool fromMic, long sequence) =>
        new(text, fromMic, sequence);

    private static string[] Texts(QueuedSpeech[]? batch) =>
        batch?.Select(line => line.Text).ToArray() ?? [];

    [Fact]
    public void TwoUtterancesWithinTheSilenceAreOneDueBatch()
    {
        var hold = new UtteranceHold();
        hold.Accept(Line("first", true, 1), 0);
        hold.Accept(Line("second", true, 2), 500);

        Assert.Null(hold.PeekDue(true, 3_999));
        Assert.Equal(new[] { "first", "second" }, Texts(hold.PeekDue(true, 4_000)));
    }

    [Fact]
    public void NothingIsDueBeforeTheSilenceElapses()
    {
        var hold = new UtteranceHold();
        hold.Accept(Line("hi", true, 1), 0);

        Assert.Null(hold.PeekDue(true, UtteranceHold.SilenceMilliseconds - 1));
        Assert.Equal(UtteranceHold.SilenceMilliseconds, hold.NextDeadline);
        Assert.NotNull(hold.PeekDue(true, UtteranceHold.SilenceMilliseconds));
    }

    [Fact]
    public void LongSpeechKeepsTheBatchHeldPastTheSilence()
    {
        var hold = new UtteranceHold();
        hold.Accept(Line("first", true, 1), 0);
        hold.NoteSpeechStarted(true);
        hold.NoteSpeechEnded(true, 9_000);

        // The old batch's silence elapsed, but the stream is still speaking.
        Assert.Null(hold.PeekDue(true, 20_000));

        // The later utterance's terminal closes the stream; the decode time
        // (9_000) starts the silence, so both lines release together at 13_000.
        hold.Accept(Line("second", true, 2), 9_100);
        Assert.Equal(new[] { "first", "second" }, Texts(hold.PeekDue(true, 13_000)));
    }

    [Fact]
    public void NewSpeechCancelsAnOlderEndTime()
    {
        var hold = new UtteranceHold();
        hold.Accept(Line("hi", true, 1), 0);
        hold.NoteSpeechStarted(true);

        Assert.Null(hold.NextDeadline);
        Assert.Null(hold.PeekDue(true, 5_000));
    }

    [Fact]
    public void SpeechEndedAtStartsTheSilence()
    {
        var hold = new UtteranceHold();
        hold.NoteSpeechStarted(true);
        hold.NoteSpeechEnded(true, 1_000); // the 1.5 s detector closes the segment
        hold.Accept(Line("hi", true, 1), 1_200); // transcript arrives later

        Assert.Null(hold.PeekDue(true, 4_999));
        Assert.NotNull(hold.PeekDue(true, 5_000));
    }

    [Fact]
    public void TerminalWithoutDecodingUsesTheTerminalTime()
    {
        var hold = new UtteranceHold();
        hold.NoteSpeechStarted(true);
        hold.Accept(Line("hi", true, 1), 2_000); // no Decoding preceded it

        Assert.Null(hold.PeekDue(true, 5_999));
        Assert.NotNull(hold.PeekDue(true, 6_000));
    }

    [Fact]
    public void DroppedCandidateRestartsTheSilenceAndAddsNoLine()
    {
        var hold = new UtteranceHold();
        hold.Accept(Line("first", true, 1), 0);
        hold.NoteSpeechStarted(true);
        hold.NoteUtteranceDropped(true, 3_200);

        Assert.Single(hold.Snapshot());
        Assert.Null(hold.PeekDue(true, 7_199));
        Assert.NotNull(hold.PeekDue(true, 7_200));
    }

    [Fact]
    public void CommitRemovesOnlyThePeekedLines()
    {
        var hold = new UtteranceHold();
        hold.Accept(Line("first", true, 1), 0);
        var batch = hold.PeekDue(true, 4_000)!;

        // A concurrent accept has a higher sequence and must survive.
        hold.Accept(Line("second", true, 2), 4_001);
        hold.CommitDue(true, batch);

        Assert.Equal(new[] { "second" }, hold.Snapshot().Select(line => line.Text));
    }

    [Fact]
    public void EachStreamHoldsItsOwnBatch()
    {
        var hold = new UtteranceHold();
        hold.Accept(Line("me", true, 1), 0);
        hold.Accept(Line("others", false, 2), 0);

        Assert.Equal(new[] { "me" }, Texts(hold.PeekDue(true, 4_000)));
        Assert.Equal(new[] { "others" }, Texts(hold.PeekDue(false, 4_000)));
    }

    [Fact]
    public void TakingOneStreamLeavesTheOther()
    {
        var hold = new UtteranceHold();
        hold.Accept(Line("me", true, 1), 0);
        hold.Accept(Line("others", false, 2), 0);

        hold.CommitDue(true, hold.PeekDue(true, 4_000)!);

        Assert.Equal(new[] { "others" }, hold.Snapshot().Select(line => line.Text));
    }

    [Fact]
    public void ClosedHoldKeepsSnapshotAndReportsNoDeadline()
    {
        var hold = new UtteranceHold();
        hold.Accept(Line("hi", true, 1), 0);
        hold.Close();

        Assert.True(hold.IsClosed);
        Assert.Single(hold.Snapshot());
        Assert.Null(hold.NextDeadline);
        Assert.Null(hold.PeekDue(true, 20_000));
        Assert.False(hold.Accept(Line("late", true, 2), 20_000));
        Assert.Single(hold.Snapshot());
    }

    [Fact]
    public void NextDeadlineIsNullWhileOpenOrWhenEmpty()
    {
        var hold = new UtteranceHold();
        Assert.Null(hold.NextDeadline);

        hold.Accept(Line("hi", true, 1), 0);
        Assert.Equal(UtteranceHold.SilenceMilliseconds, hold.NextDeadline);

        hold.NoteSpeechStarted(true);
        Assert.Null(hold.NextDeadline);
    }
}
