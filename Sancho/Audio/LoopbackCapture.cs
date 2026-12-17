using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using NAudio.CoreAudioApi;

namespace Sancho.Audio;

[SupportedOSPlatform("windows")]
internal sealed class LoopbackCapture(TimeProvider time, ILogger<LoopbackCapture> logger)
    : WasapiAudioCapture(Input.Others, DataFlow.Render, loopback: true, time, logger)
{
}
