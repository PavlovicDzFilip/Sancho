using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Sancho.Console.Agents;

internal sealed class AgentCatalog
{
    private static readonly HashSet<string> KnownBackends =
        ["dummy", .. AgentDetector.Supported.Select(agent => agent.Name)];

    private readonly ILoggerFactory _loggerFactory;
    private readonly AgentLaunchOptions _baseOptions;
    private readonly Func<string, string, IReadOnlyList<AgentService.SessionSummary>> _listSessions;
    private readonly HashSet<(string Backend, string Thread)> _claimed = [];


    internal AgentCatalog(
        ILoggerFactory loggerFactory,
        AgentLaunchOptions baseOptions,
        Func<string, string, IReadOnlyList<AgentService.SessionSummary>>? listSessions = null)
    {
        _loggerFactory = loggerFactory;
        _baseOptions = baseOptions;
        _listSessions = listSessions ?? ListSessionsCore;
    }


    internal static bool IsKnownBackend(string name) => KnownBackends.Contains(name);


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


    internal ThreadResolution ResolveThread(string backend, string directory, string? pinned)
    {
        if (pinned is not null)
        {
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

internal abstract record ThreadResolution
{
    private ThreadResolution()
    {
    }

    internal virtual string? SessionId => null;

    internal sealed record Resume(string Value) : ThreadResolution
    {
        internal override string SessionId => Value;
    }

    internal sealed record Fresh : ThreadResolution;

    internal sealed record PinnedMissing : ThreadResolution;

    internal sealed record PinnedUnavailable : ThreadResolution;
}