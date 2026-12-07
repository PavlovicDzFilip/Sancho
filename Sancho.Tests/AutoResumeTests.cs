using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console.Agents;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// Thread-based auto-resume: a pinned session is resumed exactly (or starts
/// fresh with a note when gone), and unpinned entries claim the newest
/// unclaimed session in their directory in roster order. The stable agent id
/// never depends on the thread or the directory.
/// </summary>
public class AutoResumeTests
{
    private static AgentCatalog Catalog(
        Func<string, string, IReadOnlyList<AgentService.SessionSummary>> listSessions)
        => new(NullLoggerFactory.Instance,
            new AgentLaunchOptions { WorkingDirectory = Directory.GetCurrentDirectory() },
            listSessions);

    private static AgentService.SessionSummary Session(string id)
        => new(id, DateTime.UtcNow, null, id);

    private static AgentService.SessionSummary CodexSession(
        string id, AgentService.ResumeClassification classification)
        => new(id, DateTime.UtcNow, null, id, classification);

    [Fact]
    public void PinnedThreadResumesExactlyThatSession()
    {
        var catalog = Catalog((_, _) => [Session("newest"), Session("pinned")]);

        var resolved = catalog.ResolveThread("claude", "/project", "pinned");

        Assert.Equal("pinned", resolved.SessionId);
        Assert.IsType<ThreadResolution.Resume>(resolved);
    }

    [Fact]
    public void MissingPinnedThreadStartsFreshWithNote()
    {
        var catalog = Catalog((_, _) => [Session("newest")]);

        var resolved = catalog.ResolveThread("claude", "/project", "gone");

        Assert.Null(resolved.SessionId);
        Assert.IsType<ThreadResolution.PinnedMissing>(resolved);
    }

    [Fact]
    public void SharedDirectoryEntriesClaimDistinctSessionsInRosterOrder()
    {
        var catalog = Catalog((_, _) => [Session("third"), Session("second"), Session("first")]);

        Assert.Equal("third", catalog.ResolveThread("claude", "/shared", null).SessionId);
        Assert.Equal("second", catalog.ResolveThread("claude", "/shared", null).SessionId);
        Assert.Equal("first", catalog.ResolveThread("claude", "/shared", null).SessionId);
        Assert.Null(catalog.ResolveThread("claude", "/shared", null).SessionId);
    }

    [Fact]
    public void ClaimedSessionsAreSkipped()
    {
        var catalog = Catalog((_, _) => [Session("third"), Session("second"), Session("first")]);

        var pinned = catalog.ResolveThread("claude", "/shared", "third");
        var auto = catalog.ResolveThread("claude", "/shared", null);

        Assert.Equal("third", pinned.SessionId);
        Assert.Equal("second", auto.SessionId);
    }

    [Fact]
    public void PinnedThreadsClaimBeforeUnpinnedEntries()
    {
        var catalog = Catalog((_, _) => [Session("third"), Session("second"), Session("first")]);

        // Provider order is pinned first, then auto in roster order.
        Assert.Equal("second", catalog.ResolveThread("claude", "/shared", "second").SessionId);
        Assert.Equal("third", catalog.ResolveThread("claude", "/shared", null).SessionId);
        Assert.Equal("first", catalog.ResolveThread("claude", "/shared", null).SessionId);
    }

    [Fact]
    public void ExhaustedSessionsStartFresh()
    {
        var catalog = Catalog((_, _) => [Session("only")]);

        Assert.Equal("only", catalog.ResolveThread("claude", "/shared", null).SessionId);
        Assert.Null(catalog.ResolveThread("claude", "/shared", null).SessionId);
    }

    [Fact]
    public void NoSessionForTheDirectoryStartsFresh()
    {
        var catalog = Catalog((_, _) => []);

        Assert.Null(catalog.ResolveThread("cursor", "/empty", null).SessionId);
    }

    [Fact]
    public void PinnedThreadsAreBackendScoped()
    {
        var catalog = Catalog((backend, _) => [backend == "codex"
            ? CodexSession("same-id", AgentService.ResumeClassification.Root)
            : Session("same-id")]);

        // The same session id under two backends is two claims.
        Assert.Equal("same-id", catalog.ResolveThread("claude", "/one", "same-id").SessionId);
        Assert.Equal("same-id", catalog.ResolveThread("codex", "/two", "same-id").SessionId);
    }

    [Fact]
    public void CodexAutoResumeSkipsChildAndUnknownCandidates()
    {
        var catalog = Catalog((_, _) =>
        [
            CodexSession("newest-child", AgentService.ResumeClassification.Subagent),
            CodexSession("unknown", AgentService.ResumeClassification.Unknown),
            CodexSession("root", AgentService.ResumeClassification.Root),
        ]);

        Assert.Equal("root", catalog.ResolveThread("codex", "/project", null).SessionId);
        Assert.IsType<ThreadResolution.Fresh>(catalog.ResolveThread("codex", "/project", null));
    }

    [Theory]
    [InlineData(AgentService.ResumeClassification.Subagent)]
    [InlineData(AgentService.ResumeClassification.Unknown)]
    public void CodexPinnedChildOrUnknownStartsFreshUnavailable(AgentService.ResumeClassification classification)
    {
        var catalog = Catalog((_, _) => [CodexSession("pinned", classification)]);

        var resolved = catalog.ResolveThread("codex", "/project", "pinned");

        Assert.Null(resolved.SessionId);
        Assert.IsType<ThreadResolution.PinnedUnavailable>(resolved);
    }

    [Fact]
    public void CodexPinnedRootResumesExactly()
    {
        var catalog = Catalog((_, _) => [CodexSession("pinned", AgentService.ResumeClassification.Root)]);

        Assert.Equal("pinned", catalog.ResolveThread("codex", "/project", "pinned").SessionId);
    }

    [Theory]
    [InlineData("claude")]
    [InlineData("cursor")]
    [InlineData("hermes")]
    [InlineData("codex")]
    [InlineData("dummy")]
    public void EverySupportedBackendIsKnown(string backend)
        => Assert.True(AgentCatalog.IsKnownBackend(backend));

    [Fact]
    public void UnknownBackendIsNotKnown()
        => Assert.False(AgentCatalog.IsKnownBackend("nope"));
}
