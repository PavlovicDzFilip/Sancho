# ADR-0012: The mute gate is per capture stream and gates Others in meeting mode

- Status: Accepted
- Date: 2026-12-04
- Context: F3 others-mute — in `--meeting` mode the user can mute the system
  output (other participants) independently of the microphone
- Supersedes in part:
  [ADR-0007](../mute-microphone/ADR-0007-mute-gates-at-the-audio-source.md) —
  its "`CreateLoopback` returns an unwrapped source" sentence

## Context

ADR-0007 put the mute at the microphone capture boundary so nothing captured
after the press is transcribed, metered, queued or sent, while capture keeps
running. Meeting mode already captures two streams through one recognizer: the
microphone (`Me:`) and the system output (`Others:`). ADR-0007 deliberately
left the loopback unwrapped, so a user who needed to stop Sancho hearing the
call or room could only stop capture or the whole run. The requirement is the
same mute semantics for `Others:`, independent of the microphone: F3 flips it,
F2 never affects it, both may be muted at once, and outside meeting mode F3
does nothing.

## Decision

- **One stream-neutral gate, one instance per stream.** `MicrophoneMute` is
  renamed `StreamMute`; it already holds only stream-agnostic state and gates
  any `ChannelWriter<byte[]>`. The orchestrator owns `_micMute` and
  `_othersMute`. A copy named for the system stream and an `IMute` interface
  were rejected: the copy would duplicate the silence budget and ADR-0007's
  fast-unmute semantics, and the interface would have one implementation and
  no second caller need.
- **Gate at the capture boundary.** In meeting mode `AudioSourceFactory`
  wraps the loopback source in `MutedAudioSource` with the Others instance,
  exactly as it already wraps the microphone with the mic instance. The 3 s
  byte-measured silence budget, fast unmute and no-post-decode-filtering
  semantics are unchanged and shared. The gate is byte-based, so WASAPI
  loopback and the ffmpeg/Pulse monitor behave identically.
- **One source-creation seam.** `Orchestrator.CreateAudioSources()` is the
  single place that decides which source and which mute a run gets: always
  `Create(_micMute)`, and in meeting mode additionally
  `CreateLoopback(_othersMute)`. A loopback creation failure disposes the
  already-built mic, preserving "missing loopback must not leave a running
  microphone". The factory's `Create`/`CreateLoopback` are `virtual` so a
  device-free test can prove the F2/F3 wiring without opening a device.
- **Mode-blind binding, orchestrator no-op.** `F3` maps to
  `InputCommand.ToggleOthersMute` in `KeyBindings` with no mode knowledge.
  `Orchestrator.HandleCommand` returns without touching state, history, hints
  or status when the run has no Others stream. `--meeting --notes` takes the
  same meeting path, so F3 is available there.
- **Per-key repeat suppression stays in the key layer.** `KeyboardInput` keeps
  one repeat clock per toggle key, behind one helper, so a held F2 never
  suppresses a deliberate F3 and vice versa. Interrupt and scroll touch
  neither clock.
- **Compose the four states once.** The orchestrator has one pure meeting
  hint table keyed by `(micMuted, othersMuted)` and one single-stream table
  keyed by `micMuted`; `ListeningHint`/`TranscribingHint` return the composed
  idle cue whenever their own stream is muted. The plain status helper is bare
  (no ANSI); only the interactive call site adds colour.
- **Session-only.** Mute state starts unmuted every run. There is no CLI flag,
  config key or persistence for it; the CLI surface and exit codes are
  unchanged.

## Consequences

- Muted Others speech never reaches the decoder, the meter, the queue, notes
  or the agent; an Others utterance already in progress closes on the injected
  silence and emits exactly one `Others:` line.
- The microphone path and single-stream wording are unchanged.
- `--meeting` on macOS remains unsupported; this change adds no platform
  support and no platform-specific mute code.
- The gate lives behind `IAudioSource`, so the capture adapters stay plain and
  the presentation layer is not a dependency of the mute path.
