using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Sancho.Console.LocalCommands;
using Sancho.Console.UI;

namespace Sancho.Console.Orchestration;

internal sealed class LocalLane : IDisposable
{
    private readonly Channel<string> _commands = Channel.CreateUnbounded<string>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });

    private readonly LocalCommand _localCommand;
    private readonly Func<string> _resolveDirectory;
    private readonly ILogger<LocalLane> _logger;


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
        catch (Exception ex)
        {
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
                    _logger.LogError(ex, "Local command failed");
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