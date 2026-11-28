# ADR-0006: Level-only speech gate

- Status: Accepted
- Date: 2026-11-28
- Supersedes: ADR-0005's multi-stage decision (architecture, event and escape hatch remain)
- Context: short real words ("Ok", "Right", "Yes") were dropped by the ADR-0005 gate

## Context

ADR-0005's gate rejected a decoded candidate unless it passed a minimum active
run, syllabic modulation and spectral-shape variability. It suppressed phantoms,
but it also dropped real one-syllable words, which are exactly what the user
needs for agent commands. Calibration on the real fixture also showed the
spectral-shape stage was unsound: the fixture is bass-heavy, so its band ratio
was far below the threshold and the gate would reject ordinary speech.

The user's direction: **just cut any input below a level X, where X is quiet
speech.** No duration condition, no shape condition.

## Decision

`SpeechEvidenceGate.Evaluate` keeps one rule:

- Compute the RMS level of every 25 ms frame (10 ms hop) across the decoded
  16 kHz buffer.
- Accept if the loudest frame is at or above **−40 dBFS** (`MinFrameLevelDb`);
  otherwise reject with `TooQuiet`.
- Buffers shorter than one frame reject with `TooShort`.

Nothing else. No minimum run, no modulation, no spectral variability, no
duration, no phrase list. VAD/segmentation is untouched; the gate still runs
post-decode and still emits `CandidateDropped` on rejection. The loudest-frame
statistic is what lets a 60–120 ms word survive inside a long buffer.

## Why −40 dBFS

Measured frame levels (25 ms RMS) on the real fixture and the non-speech suite:

| Input | Loudest frame |
|---|---|
| Quiet real speech (`Recording.m4a`) | −35.4 dBFS |
| Synthetic words, 60–350 ms | ≥ −26 dBFS |
| Room tone | −41.6 dBFS |
| 240 Hz hum | −41.3 dBFS |
| White noise −50 dBFS RMS | −49.3 dBFS |

−40 dBFS sits between quiet speech and the room's stationary noise, with about
4.6 dB of speech margin and 1.3 dB over the loudest hum. The threshold is an
internal constant; it is not configurable.

## Consequences

- Short words pass; the dropped-word regression is fixed without touching VAD.
- Level is absolute, so mic gain matters. A very quiet talker or a low-gain
  device can fall below the threshold; raising the gain (or lowering the
  constant) is the remedy. Relative contrast was considered and rejected by the
  user as overcomplicated.
- **Accepted residuals:** a loud steady tone, music, or a high-contrast
  transient can pass the threshold and whisper may still hallucinate from it.
  A level test cannot distinguish those from speech. The text filter still
  removes punctuation-only and `[TAG]` output.
- Amplitude-modulated room tone above −40 dBFS is no longer rejected. The
  phantom criteria apply to quiet stationary noise, which is the reported case.
