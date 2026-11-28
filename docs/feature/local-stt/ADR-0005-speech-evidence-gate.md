# ADR-0005: Post-decode speech-evidence gate for phantom transcripts

- Status: Accepted; decision superseded in part by ADR-0006 (level-only threshold)
- Date: 2026-11-27
- Context: phantom transcripts on silence/room tone (feature `whisper-hallucination-silence`)

## Context

When nobody speaks, whisper still returns a plausible sentence — often a short
greeting, sometimes a full invented sentence — and sancho forwards it to the agent,
appends it to `--notes`, or shows it as "Me:"/"Others:" in `--meeting`. The existing
`IsNoiseTranscript` filter only rejects punctuation-only and bracketed/parenthesised
tag output; word-shaped hallucinations pass. Every candidate that reaches `Completed`
has already cost a whisper decode, so the smallest sound change is a pure audio gate
that judges the exact 16 kHz buffer whisper just decoded.

`org.k2fsa.sherpa.onnx` 1.13.5 was inspected: `OfflineRecognizerResult` exposes only
`Text`, `Tokens`, `Timestamps` and `Durations`. There is no per-token probability,
log-probability or no-speech signal, and the decoder is `greedy_search`. The gate is
therefore **audio-evidence-only**, with no model change or download.

## Decision

`SpeechEvidenceGate` (internal, BCL-only leaf in `Sancho.Console/Transcription`) runs
after the decode, outside `_decodeLock`, and returns a typed rejection or accepted.
`LocalTranscriptionService` emits either `Completed` or the new
`TranscriptionEvent.CandidateDropped`; the orchestrator writes agent/notes only on
`Completed` and resets the idle hint on both. The share of `RunStreamAsync` means
default mode, `--notes`, `--meeting` (both streams) and the shutdown flush all use
the same rule.

Stages, each biased toward dropping:

1. `TooShort` / `Silent` — frame energy p95 below −65 dBFS.
2. `StationaryNoise` — global p95 − p10 below 6 dB.
3. `NoSustainedSpeech` — the longest run of frames above `floor + 6 dB` is shorter
   than 200 ms. (The run threshold is relative, not additionally clamped to −65 dBFS:
   an absolute clamp cut into quiet speech and made the decision level-dependent. The
   −65 dBFS absolute floor still backs the `Silent` check.)
4. `StationaryNoise` — run p50 − run p10 below 3 dB (a plateau).
5. `NoSyllabicModulation` — fewer than two sign changes of the run's 50 ms block
   envelope around its midpoint.
6. `NoSpectralChange` — mean spectral-shape variability below `MinSpectralVariability`.

The spectral stage is the primary discriminator. For each 25 ms frame of the 70 Hz
high-passed probe (frame 0 skipped to avoid the filter startup), a 10-component
descriptor is computed: normalized short-lag autocorrelations at lags
`[1, 2, 4, 8, 16, 32, 64, 128, 200]` plus the zero-crossing rate. The statistic is the
**mean over components of the mean absolute deviation (MeanAD) about the component
median** across the probe's frames. It measures *change*, not absolute high-band
energy: speech's short-time shape moves with phonemes and formants, while a steady or
amplitude-modulated hum, a pure tone and stationary room tone keep a constant
normalized shape. Every relative test is amplitude-invariant, so a quiet utterance is
accepted like a loud one.

### Why the band-ratio/voicing design was removed

Revision r5 used a 400–3000 Hz / 70 Hz-high-pass band ratio plus pitch/voicing. It was
rejected during mandatory calibration: `Recording.m4a` is bass-heavy (band ratio
p10/p50/p90 = 0.0037/0.0641/0.6264, mean 0.194; only ~6–8% of energy above 70 Hz lies in
400–3000 Hz), while 200–360 Hz hums sit in the same band. No threshold separated the
real voice from the hums; the band-ratio and pitch/voicing code was removed rather than
shipped. The replacement measures spectral change, which is independent of the voice's
absolute spectral balance.

## Calibration (this machine, `Sancho.Tests/fixtures/Recording.m4a`)

`S` = normalized speech; `H` = highest case that must reject (coloured room tone). The
gate's probe is the loudest active run; whole-buffer values are also shown.

| Signal | Variability |
|---|---|
| Real fixture, raw / normalized −20 dBFS / normalized ×0.1 (whole buffer) | 0.2445 / 0.2465 / 0.2450 |
| Real fixture, gate probe, normalized / ×0.1 | 0.1839 / 0.1563 |
| Coloured room tone (LP rumble + hiss + 15 dB AM) | 0.0747 |
| White noise −50 dBFS | 0.0351 |
| Hums 120/180/240/300/360 Hz (harmonics + 15 dB AM) | 0.0026–0.0128 |
| 100 Hz tone + hiss, 10/20 dB SNR + AM | 0.0084 / 0.0023 |
| Pure 300/800 Hz + AM | 0.0005 / 0.0009 |

`S = 0.1839` (probe) / 0.2465 (whole), `H = 0.080` (reference room tone 0.080; measured
0.0747). Amplitude invariance was verified on the real fixture: raw (−49 dBFS RMS) and
normalized (−20) produce the same descriptor and variability; the raw end-to-end decode
test is accepted after making the run threshold relative. The rule `T ≥ H + 0.02` and
`T ≤ S − 0.05` gives a feasible range of
0.10–0.134; **`T = MinSpectralVariability = 0.11`** is frozen, leaving ~0.03 above
the room tone and ~0.074 below the real normalized probe (0.136 below whole-buffer
speech). The descriptor's lag-200 component carries ~1/√200 ≈ 0.07 estimation noise per
frame; averaging over the run keeps the stationary cases below T, and the room-tone
margin absorbs the remainder. A 600 s (9.6 M-sample) gate evaluation measured ≈93 ms,
inside the 100 ms budget.

## Test-only normalization (criterion 5)

`Recording.m4a` is very quiet (mean −49.1 dBFS, peak −32.2 dBFS). The VAD opens only
between −63.3 and −59.7 dBFS RMS, so a raw −20 dB (−69.4 dBFS) never opens a segment.
The product does **not** normalize or AGC, and `SileroVad.Threshold` is unchanged. Test
setup normalizes the loaded fixture to −20 dBFS RMS (`AudioFixture.NormalizeToRms`, gain
≈ +29.2 dB, peak ≈ −3.0 dBFS, no clip), then applies `SyntheticAudio.Attenuate(20 dB)`,
yielding ≈ −40 dBFS RMS — safely above the VAD floor. The test fails (never skips) when
the model and fixture are present.

## Consequences

- Thresholds are internal constants; no config key, CLI flag, model, dependency or
  prompt is added. Rejections log at `Debug` with the reason and text only.
- The gate is model-size independent (PCM-only) and platform-neutral.
- Accepted residuals, documented deliberately:
  - **Spectrally varying tonal sources** (motor ramps, sirens, music, singing) can pass
    because their shape moves like speech. This is the no-classifier trade-off,
    including music in `--meeting`.
  - **Sustained steady vowels** with no formant movement are dropped (false negative);
    the user prioritised "no phantoms" and accepted short/quiet speech false negatives,
    and this edge case is recorded here.
  - **Very short** (under 200 ms active) or **very quiet** utterances are dropped.
- High-F0 voices and whispered speech are not rejected by construction (no pitch band);
  a time-varying whisper-like test exercises the accepted whispered case.
