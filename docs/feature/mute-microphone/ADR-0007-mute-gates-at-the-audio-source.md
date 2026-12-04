# ADR-0007: Mute is enforced at the microphone audio-source boundary

- Status: Accepted; superseded in part by
  [ADR-0012](../meeting-others-mute/ADR-0012-gate-others-at-the-capture-boundary.md)
  for the meeting-mode Others stream
- Date: 2026-11-28
- Context: F4 mute-microphone — the user can switch the microphone off and back
  on with one key while Sancho keeps running

## Context

The microphone feeds a bounded (~30 s) channel that the VAD/whisper transcriber
consumes in real time. A mute that filtered decoded text would still capture,
segment and decode the user's speech, and could still trip the meter, clipping
warning and speech gate. The requirement is that nothing captured at or after
the press is transcribed, displayed, queued, sent or metered, while capture
itself never stops and `--meeting` keeps transcribing the system output.

## Decision

`StreamMute` sits in the Audio layer and gates every captured chunk before
it reaches the transcription channel:

- **Live** (unmuted, budget spent): forward the chunk through the level tracker
  and into the channel.
- **Muting**: replace the first **3 s of captured audio with digital silence**,
  then discard the rest. The budget is counted in bytes (144,000 = 24,000 Hz ×
  2 bytes × 3 s), so irregular `ReadAsync` sizes on the ffmpeg path still sum to
  the full gap; a chunk count would not. Two seconds — enough in theory to
  exceed silero's 1.5 s `MinSilenceDuration` — did not reliably close the
  segment through the real pipeline (decay plus 500 ms batching), so three
  seconds is what the VAD actually needs; it closes the utterance that was in
  progress at the press. Nothing captured after the press is written.
- **Fast unmute**: on the first post-unmute chunk with budget left, emit the
  remaining silence first, then forward the captured chunk unchanged. This
  keeps pre- and post-mute speech as separate utterances without discarding
  real post-unmute audio.

The gate is an `IAudioSource` decorator (`MutedAudioSource`) wrapping the one
microphone source the factory builds. It applies the gate to every captured
chunk before the chunk reaches the publish-boundary writer, so muted and
injected-silence audio is what the meter sees. Metering itself stays at the
publish boundary in `LevelTrackedWriter`, and the capture adapters stay plain.
In meeting mode `CreateLoopback` wraps the system-output source in the same
decorator with its own `StreamMute` instance, so `Others:` is gated
independently; see ADR-0012. One `StreamMute` per stream is owned by the
orchestrator and passed to the factory, so `--notes` and the default run use
the same microphone instance.

Transcription stays mute-unaware: `LocalTranscriptionService` is unchanged, and
mute acts before audio enters its input. No post-decode text filtering is used.

## Consequences

- Muted speech never reaches the decoder, the meter or the clipping detector.
- The injection is size-agnostic and identical on both capture backends.
- Silence emitted for the gap cannot itself produce a transcript (the VAD needs
  speech to open a segment).
- Repeat suppression lives in the key reader, not in the mute state: the mute
  stays an unconditional flip and the key layer ignores held-key repeats within
  a window above the OS repeat delay.
- Mute is session-only; every run starts unmuted. There is no config key, CLI
  flag or persistence.
