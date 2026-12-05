using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console.Config;
using Sancho.Console.Transcription;
using Xunit;

namespace Sancho.Tests;

public sealed class DecodeLoadHarnessTests
{
    private readonly ITestOutputHelper _output;

    public DecodeLoadHarnessTests(ITestOutputHelper output) => _output = output;

    [Fact]
    [Trait("Category", "Slow")]
    public async Task ReportsSharedRecognizerLoadForOneTwoAndThreeAgents()
    {
        var fixtureDir = Path.Combine(AppContext.BaseDirectory, "fixtures");
        var fixture = Directory.Exists(fixtureDir)
            ? Directory.GetFiles(fixtureDir).FirstOrDefault(path =>
                new[] { ".wav", ".m4a", ".mp3", ".aac", ".flac" }
                    .Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            : null;
        if (fixture is null)
            Assert.Skip("No recorded speech fixture is available.");

        var modelDir = Path.Combine(SanchoPaths.ModelsDir, WhisperModels.Small.ModelDirName);
        if (!Directory.Exists(modelDir))
            Assert.Skip("Whisper model not downloaded yet — run sancho once (downloads small.en).");

        var pcm = await AudioFixture.LoadAs24kMonoPcm16Async(fixture, TestContext.Current.CancellationToken);
        var service = new LocalTranscriptionService(
            NullLogger<LocalTranscriptionService>.Instance,
            new LocalSttModels(NullLogger<LocalSttModels>.Instance, WhisperModels.Small));

        var reports = new List<string>();
        foreach (var count in new[] { 1, 2, 3 })
        {
            var streams = Enumerable.Range(1, count)
                .Select(index => ($"agent-{index}", true,
                    AudioFixture.Chunked(pcm, ChunkSamples: 2400)))
                .ToArray();

            await foreach (var _ in service.TranscribeStreamsAsync(streams,
                               ct: TestContext.Current.CancellationToken))
            {
            }

            reports.Add($"N={count}: " + string.Join("; ", service.StreamMetrics.Select(pair =>
                $"{pair.Key.AgentId} chunks={pair.Value.ChunksReceived} " +
                $"decodes={pair.Value.DecodesCompleted}/{pair.Value.DecodesAttempted} " +
                $"decodeMs={pair.Value.DecodeTime.TotalMilliseconds:F0} " +
                $"lockWaitMs={pair.Value.LockWaitTime.TotalMilliseconds:F0} " +
                $"drops={pair.Value.DroppedChunks}")));
        }

        _output.WriteLine("N | agent | chunks | decode attempted/completed | decode ms | lock wait ms | drops");
        foreach (var report in reports)
            _output.WriteLine(report);
        Assert.Equal(3, reports.Count);
        Assert.All(reports, report => Assert.Contains("decodeMs=", report));
        Assert.All(service.StreamMetrics.Values, metrics =>
        {
            Assert.True(metrics.ChunksReceived > 0);
            Assert.Equal(metrics.DecodesAttempted, metrics.DecodesCompleted);
        });
    }
}
