using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Sancho.Console.Cli;
using Sancho.Console.LocalCommands;

namespace Sancho.Console.Orchestration;

/// <summary>
/// One agent's serial <c>!</c> lane: an unbounded, non-blocking hand-off and a
/// single consumer that runs each command in that agent's directory. A command
/// never waits behind a turn, and a busy turn never waits behind a command.
/// </summary>
internal sealed class LocalLane : IDisposable
{
    private readonly Channel<string> _commands = Channel.CreateUnbounded<string>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
    private readonly LocalCommand _localCommand;
    private readonly Func<string> _resolveDirectory;
    private readonly ILogger<LocalLane> _logger;

    // True once the lane is closed to new commands: shutdown has begun, or the
    // consumer gave up. A commit in the handoff window is refused so the draft
    // is kept instead of being silently dropped.
    private volatile bool _stopped;

    internal LocalLane(
        ILocalCommandRunner runner,
        Display display,
        string agentId,
        Func<string> resolveDirectory,
        ILogger<LocalLane> logger)
    {
        _localCommand = new LocalCommand(runner, display, agentId);
        _resolveDirectory = resolveDirectory;
        _logger = logger;
    }

    internal bool TryPost(string command) => !_stopped && _commands.Writer.TryWrite(command);

    internal void Stop() => _stopped = true;

    internal void Complete() => _commands.Writer.TryComplete();

    internal async Task RunAsync(CancellationToken ct)
    {
        string workingDirectory;
        try
        {
            workingDirectory = _resolveDirectory();
        }
        catch (UsageError ex)
        {
            // The lane cannot run anything. Close it so later `!` commits are
            // refused and keep the user's draft instead of being accepted and
            // silently dropped.
            _stopped = true;
            _commands.Writer.TryComplete();
            _logger.LogError("Cannot run local commands: {Message}", ex.Message);
            return;
        }

        try
        {
            await foreach (var command in _commands.Reader.ReadAllAsync(ct))
            {
                try
                {
                    await _localCommand.RunAsync(command, workingDirectory, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Local command failed.");
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    public void Dispose()
    {
        Stop();
        Complete();
    }
}
