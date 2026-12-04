using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console.Agents;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// Every agent resumes its own directory's latest session; no store for that
/// directory starts fresh. The --continue picker is gone.
/// </summary>
public class AutoResumeTests
{
    [Fact]
    public void ResolvesTheNewestSessionForTheEntryDirectory()
    {
        var calls = new List<(string Backend, string Directory)>();
        var catalog = new AgentCatalog(
            NullLoggerFactory.Instance,
            new AgentLaunchOptions { WorkingDirectory = Directory.GetCurrentDirectory() },
            (backend, directory) =>
            {
                calls.Add((backend, directory));
                return directory == "/project"
                    ? [
                        new AgentService.SessionSummary("newest", DateTime.UtcNow, null, "newest"),
                        new AgentService.SessionSummary("older", DateTime.UtcNow.AddDays(-1), null, "older"),
                    ]
                    : [];
            });

        Assert.Equal("newest", catalog.ResolveLatestSession("claude", "/project"));
        Assert.Equal(("claude", "/project"), Assert.Single(calls));
    }

    [Fact]
    public void NoSessionForTheDirectoryStartsFresh()
    {
        var catalog = new AgentCatalog(
            NullLoggerFactory.Instance,
            new AgentLaunchOptions(),
            (_, _) => []);

        Assert.Null(catalog.ResolveLatestSession("cursor", "/empty"));
    }

    [Fact]
    public void LatestSessionIdUsesTheStoresNewestFirstContract()
    {
        var sessions = new[]
        {
            new AgentService.SessionSummary("first", DateTime.UtcNow, null, "first"),
            new AgentService.SessionSummary("second", DateTime.UtcNow.AddHours(-1), null, "second"),
        };

        Assert.Equal("first", AgentCatalog.LatestSessionId(sessions));
        Assert.Null(AgentCatalog.LatestSessionId([]));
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
