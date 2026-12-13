using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Sancho.Console.Agents;

/// <summary>
/// The one backend-name mapping: known names, availability, each backend's
/// session store, and service construction for one agent directory. Program
/// owns the constructed service's lifetime; this type owns no process.
/// </summary>
internal sealed class AgentCatalog
{
    private static readonly HashSet<string> KnownBackends =
        ["dummy", .. AgentDetector.Supported.Select(agent => agent.Name)];

    private readonly ILoggerFactory _loggerFactory;
    private readonly AgentLaunchOptions _baseOptions;
    private readonly Func<string, string, IReadOnlyList<AgentService.SessionSummary>> _listSessions;
    private readonly HashSet<(string Backend, string Thread)> _claimed = [];

    /// <param name="loggerFactory">Creates backend loggers.</param>
    /// <param name="baseOptions">Shared launch settings.</param>
    /// <param name="listSessions">
    /// Test seam for the real per-backend stores; production leaves it null.
    /// </param>
    internal AgentCatalog(
        ILoggerFactory loggerFactory,
        AgentLaunchOptions baseOptions,
        Func<string, string, IReadOnlyList<AgentService.SessionSummary>>? listSessions = null)
    {
        _loggerFactory = loggerFactory;
        _baseOptions = baseOptions;
        _listSessions = listSessions ?? ListSessionsCore;
    }

    /// <summary>True for every backend name the CLI and roster accept.</summary>
    internal static bool IsKnownBackend(string name) => KnownBackends.Contains(name);

    /// <summary>Throws when the backend is not usable; the no-roster run keeps today's exit 2.</summary>
    internal static void Verify(string backend)
    {
        switch (backend)
        {
            case "dummy":
                return;
            case "claude":
                ClaudeCodeAgentService.VerifyAvailable("claude");
                return;
            case "cursor":
                CursorAgentService.VerifyAvailable();
                return;
            case "hermes":
                HermesAgentService.VerifyAvailable();
                return;
            case "codex":
                CodexAgentService.VerifyAvailable();
                return;
            default:
                throw new UnreachableException($"Unknown agent backend '{backend}'.");
        }
    }

    /// <summary>Availability without throwing; a roster run turns a false into an errored row.</summary>
    internal bool IsAvailable(string backend)
    {
        try
        {
            Verify(backend);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// Resolves one entry's resume thread. A pinned id is claimed first and
    /// resumed exactly; when absent or not positively resumable the entry starts
    /// fresh with the corresponding pinned outcome.
    /// Otherwise the newest unclaimed session in that directory is claimed, or
    /// the entry starts fresh when none is left.
    /// </summary>
    internal ThreadResolution ResolveThread(string backend, string directory, string? pinned)
    {
        if (pinned is not null)
        {
            // Claim the pin even if the store no longer has it, so no unpinned
            // entry can claim that identity later.
            _claimed.Add((backend, pinned));
            var match = _listSessions(backend, directory).FirstOrDefault(session => session.Id == pinned);
            if (match is null)
                return new ThreadResolution.PinnedMissing();
            if (backend == "codex" && match.Resume != AgentService.ResumeClassification.Root)
                return new ThreadResolution.PinnedUnavailable();
            return new ThreadResolution.Resume(pinned);
        }

        foreach (var session in _listSessions(backend, directory))
        {
            if (backend == "codex" && session.Resume != AgentService.ResumeClassification.Root)
                continue;
            if (_claimed.Add((backend, session.Id)))
                return new ThreadResolution.Resume(session.Id);
        }

        return new ThreadResolution.Fresh();
    }

    /// <summary>Constructs one backend for one agent directory; never starts a process.</summary>
    internal AgentService Create(
        string backend,
        string directory,
        string? sessionId,
        string? permissionMode = null,
        IReadOnlyList<string>? additionalArguments = null)
    {
        if (!AgentPermissionModes.IsSupported(backend, permissionMode))
            throw new InvalidOperationException(
                $"Permission mode '{permissionMode}' is not supported for backend '{backend}'.");

        var options = _baseOptions with
        {
            WorkingDirectory = directory,
            PermissionMode = permissionMode,
            AdditionalAgentArguments = additionalArguments ?? Array.Empty<string>()
        };
        switch (backend)
        {
            case "dummy":
                return new DummyAgentService();
            case "claude":
                return new ClaudeCodeAgentService(
                    "claude", null, sessionId,
                    _loggerFactory.CreateLogger<ClaudeCodeAgentService>(), options);
            case "cursor":
                return new CursorAgentService(
                    sessionId, _loggerFactory.CreateLogger<CursorAgentService>(), options);
            case "hermes":
                return new HermesAgentService(
                    sessionId, _loggerFactory.CreateLogger<HermesAgentService>(), options);
            case "codex":
                return new CodexAgentService(
                    sessionId, _loggerFactory.CreateLogger<CodexAgentService>(), options);
            default:
                throw new UnreachableException($"Unknown agent backend '{backend}'.");
        }
    }

    private static IReadOnlyList<AgentService.SessionSummary> ListSessionsCore(
        string backend, string directory)
    {
        switch (backend)
        {
            case "dummy":
                return [];
            case "claude":
                return ClaudeCodeAgentService.ListSessions(
                    ClaudeCodeAgentService.DefaultSessionRoot(), directory);
            case "cursor":
                return CursorAgentService.ListSessions(
                    CursorAgentService.DefaultSessionRoot(), directory);
            case "codex":
                return CodexAgentService.ListAllSessions(
                    CodexAgentService.DefaultSessionRoot(), directory);
            case "hermes":
                return new HermesAgentService(
                    null, NullLogger<HermesAgentService>.Instance).ListSessions(directory);
            default:
                throw new UnreachableException($"Unknown agent backend '{backend}'.");
        }
    }
}

/// <summary>One entry's resolved resume session; a missing pin starts fresh with a note.</summary>
internal abstract record ThreadResolution
{
    private ThreadResolution() { }

    internal virtual string? SessionId => null;
    internal sealed record Resume(string Value) : ThreadResolution
    {
        internal override string SessionId => Value;
    }
    internal sealed record Fresh : ThreadResolution;
    internal sealed record PinnedMissing : ThreadResolution;
    internal sealed record PinnedUnavailable : ThreadResolution;
}
