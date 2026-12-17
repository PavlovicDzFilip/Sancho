using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using NAudio.CoreAudioApi;

namespace Sancho.Audio;

[SupportedOSPlatform("windows")]
internal sealed class MicrophoneCapture(TimeProvider time, ILogger<MicrophoneCapture> logger)
    : WasapiAudioCapture(Input.Me, DataFlow.Capture, loopback: false, time, logger)
{
}
