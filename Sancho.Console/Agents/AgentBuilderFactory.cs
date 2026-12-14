using Microsoft.Extensions.Logging;
using System.Runtime.CompilerServices;

namespace Sancho.Console.Agents;

public sealed class AgentBuilderFactory
{
    private readonly IReadOnlyDictionary<string, IAgentBuilder> _builders;

    public AgentBuilderFactory(
        IEnumerable<AgentConfig> configurations,
        ILoggerFactory loggerFactory,
        string? path = null)
    {
        Configurations = configurations.ToArray();
        _builders = CreateBuilders(loggerFactory, path)
            .ToDictionary(builder => builder.Name, StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<AgentConfig> Configurations { get; }

    public IReadOnlyList<IAgentBuilder> Builders => _builders.Values.ToArray();

    public IAgentBuilder? FindBuilder(string name)
        => _builders.GetValueOrDefault(name);

    public IAgent Build(AgentConfig config)
    {
        if (string.Equals(config.Backend, "dummy", StringComparison.OrdinalIgnoreCase))
            return new DummyAgentService();

        var builder = FindBuilder(config.Backend);
        if (builder is null)
            return new UnavailableAgent(
                $"Agent '{config.Backend}' is invalid because its CLI is not available on PATH.");

        try
        {
            return builder.Build(config);
        }
        catch (ArgumentException ex)
        {
            return new UnavailableAgent($"Agent '{config.Backend}' has invalid settings: {ex.Message}");
        }
    }

    private static IEnumerable<IAgentBuilder> CreateBuilders(ILoggerFactory loggerFactory, string? path)
    {
        foreach (var supported in AgentDetector.Supported)
        {
            var available = AgentDetector.IsBackendOnPath(supported.Name, path);
            if (!available)
                continue;

            yield return new AgentBuilder(
                supported.Name,
                AgentPermissionModes.ForBackend(supported.Name),
                config => BuildAgent(config, loggerFactory));
        }
    }

    private static IAgent BuildAgent(AgentConfig config, ILoggerFactory loggerFactory)
    {
        var options = new AgentLaunchOptions
        {
            WorkingDirectory = config.Directory,
            PermissionMode = config.Permission,
            AdditionalAgentArguments = config.AdditionalArguments
        };
        return config.Backend.ToLowerInvariant() switch
        {
            "claude" => new ClaudeCodeAgentService(
                "claude", config.SessionId,
                loggerFactory.CreateLogger<ClaudeCodeAgentService>(), options),
            "cursor" => new CursorAgentService(
                config.SessionId, loggerFactory.CreateLogger<CursorAgentService>(), options),
            "hermes" => new HermesAgentService(
                config.SessionId, loggerFactory.CreateLogger<HermesAgentService>(), options),
            "codex" => new CodexAgentService(
                config.SessionId, loggerFactory.CreateLogger<CodexAgentService>(), options),
            _ => throw new InvalidOperationException($"Unsupported agent backend '{config.Backend}'.")
        };
    }

    private sealed class AgentBuilder(
        string name,
        IReadOnlyList<AgentPermission> permissions,
        Func<AgentConfig, IAgent> build) : IAgentBuilder
    {
        public string Name { get; } = name;
        public IReadOnlyList<AgentPermission> Permissions { get; } = permissions;

        public IAgent Build(AgentConfig config)
        {
            if (!string.Equals(config.Backend, Name, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"Builder '{Name}' cannot build '{config.Backend}'.", nameof(config));
            if (!AgentPermissionModes.IsSupported(Name, config.Permission))
                throw new ArgumentException(
                    $"Permission '{config.Permission}' is not supported by '{Name}'.", nameof(config));
            return build(config);
        }
    }

    private sealed class UnavailableAgent(string failure) : IAgent
    {
        private readonly System.Threading.Channels.Channel<string> _messages =
            System.Threading.Channels.Channel.CreateUnbounded<string>();

        public string? SessionId => null;

        public void Send(string message)
        {
            if (!_messages.Writer.TryWrite(message))
                throw new InvalidOperationException("Agent is stopped.");
        }

        public bool Interrupt() => false;

        public async IAsyncEnumerable<AgentEvent> RunAsync(
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            yield return new AgentEvent.Error(failure);
            yield return AgentEvent.Ready.Instance;
            await foreach (var _ in _messages.Reader.ReadAllAsync(ct))
            {
                yield return new AgentEvent.Error(failure);
                yield return AgentEvent.TurnComplete.Instance;
                yield return AgentEvent.Ready.Instance;
            }
        }
    }
}