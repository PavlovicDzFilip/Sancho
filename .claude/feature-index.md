# Feature index

A short catalog of what Sancho does and why. One entry per feature: **what it does
now** and **why it is there**. Two or three lines each — the detail belongs in the
spec and the code, not here.

The `product` agent reads this before writing a new spec and adds the new entry after.
If a request contradicts an existing entry, surface the conflict instead of diverging.

## Features

### whisper-hallucination-silence — shipped
**What it does now:** Silence, room tone and steady low-level noise produce no
transcript line, agent turn or notes entry in any mode; real speech still passes.
**Why it is there:** Quiet-idle audio was emitting plausible phantom lines, which the
agent acted on and notes recorded as if spoken.

### typed-input — unknown
**What it does now:** Intended: type a single-line message and press Enter, and it is
handled exactly like one spoken utterance in every mode. Not confirmed in the product.
**Why it is there:** Sancho was speech-only, so a user who could not talk — in a
meeting, a shared room or on a call — had no way to send a message.

### short-word-recall — active
**What it does now:** Intended: single words ("Ok", "Right", "Yes", "No", "Stop",
"Thanks") are delivered like longer speech, judged only by level contrast against the
noise floor. In progress.
**Why it is there:** The phantom-suppression gate was tuned for multi-syllable speech;
its duration and shape tests silently dropped real one-syllable utterances.

### local-stt — shipped
**What it does now:** Transcription runs fully on-device via sherpa-onnx offline whisper
with silero VAD; no network and no OpenAI backend. Model size is selectable
(tiny, base, small, medium).
**Why it is there:** Sancho is meant to be fully offline — audio and text never leave
the machine.

### runtime-instance-management — planned
**What it does now:** Not built. Intended: with focus on the sidebar, Up/Down move
the highlight and Enter selects an instance; Delete removes the selected instance
and its saved entry; a Ctrl+key adds a new one. Rename is under consideration.
**Why it is there:** F7 gives a fixed set of instances defined at launch; the user
wants basic management of that list from the sidebar without restarting. Idea
recorded in `docs/feature/instance-management/idea.md`.

## Conflicts

Cross-feature conflicts that needed a decision, so the next request does not relitigate
them:

_(none yet)_
