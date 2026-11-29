# Audio device recovery (idea only)

Status: **captured, not planned, not started.** No work until the user asks.

Idea as described by the user (2026-11-29):

- Bluetooth headphones power themselves off / disconnect, so Sancho stops hearing
  the user mid-session.
- Investigate what actually happens on a disconnect (does it throw, log, or just go
  silent?) and handle it deliberately: surface it clearly, then pause, retry, or
  reopen the default input device and resume — without restarting Sancho.

Current behaviour (verified 2026-11-29):

- Windows `MicrophoneAudioSource`: `WaveInEvent.RecordingStopped` logs
  `Recording stopped with error` at Error and completes the capture channel. There
  is no reopen and no device switch; the orchestrator's ~30 s audio buffer keeps
  recent audio but is not a recovery mechanism.
- ffmpeg path (macOS/Linux): confirm what happens when ffmpeg exits on device loss.

Open questions:

- Desired policy: tell the user and stop, auto-retry the same device, or switch to
  the OS default input?
- Meeting mode: recover the mic stream only, or also the loopback/system stream?
- Does losing the headphones also change the OS default input (OS-dependent)?
- How long to retry before giving up, and how the user is told.

Cross-platform: Windows (NAudio) and macOS/Linux (ffmpeg) both need a policy.
