using System.Threading.Channels;

using Microsoft.Extensions.Logging;

namespace Sancho.Console.Audio;

/// <summary>Owns one loopback source, capture channel, and fan-out pump.</summary>
internal sealed class LoopbackCaptureSession : IAsyncDisposable
{
    private readonly ILogger _logger;
    private readonly IAudioSource _source;
    internal StreamFanOut FanOut { get; }
    private readonly Func<IEnumerable<AudioLevelMonitor>> _monitors;
    private readonly CancellationTokenSource _stop;
    private readonly Channel<byte[]> _channel = Channel.CreateBounded<byte[]>(
        new BoundedChannelOptions(300) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true });
    private Task? _capture;
    private Task? _pump;

    internal LoopbackCaptureSession(
        IAudioSource source,
        StreamFanOut fanOut,
        Func<IEnumerable<AudioLevelMonitor>> monitors,
        ILogger logger,
        CancellationToken runToken)
    {
        _logger = logger;
        _source = source;
        FanOut = fanOut;
        _monitors = monitors;
        _stop = CancellationTokenSource.CreateLinkedTokenSource(runToken);
    }

    internal Task Completion => _capture ?? Task.CompletedTask;
    internal bool IsLive => _capture is { IsCompleted: false };

    internal async Task StartAsync()
    {
        if (_capture is not null)
            return;

        if (_source is not ICaptureReadiness readiness)
            throw new InvalidOperationException("The selected system audio source cannot confirm capture readiness.");

        _capture = _source.CaptureAsync(_channel.Writer, _stop.Token);
        _pump = PumpAsync(_stop.Token);
        var completed = await Task.WhenAny(readiness.CaptureReady, _capture).ConfigureAwait(false);
        if (completed == _capture)
        {
            await _capture.ConfigureAwait(false);
            throw new InvalidOperationException("System audio capture ended before it became ready.");
        }

        await readiness.CaptureReady.ConfigureAwait(false);
    }

    private async Task PumpAsync(CancellationToken cancellationToken)
    {
        await foreach (var chunk in _channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            foreach (var monitor in _monitors())
                monitor.Update(chunk);
            FanOut.Publish(chunk);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        try
        {
            if (_capture is not null)
                await _capture.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "System audio stopped during cleanup");
        }
        finally
        {
            _channel.Writer.TryComplete();
        }

        try
        {
            if (_pump is not null)
                await _pump.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "System audio stopped during cleanup");
        }
        finally
        {
            (_source as IDisposable)?.Dispose();
            _stop.Dispose();
        }
    }
}
