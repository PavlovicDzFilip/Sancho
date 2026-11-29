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

### audio-device-recovery — planned
**What it does now:** Not built. Today a disconnected or powered-off microphone stops
capture: NAudio logs "Recording stopped with error" and the stream completes, with no
automatic retry or device switch.
**Why it is there:** Bluetooth headphones power off on their own, so Sancho can go
deaf mid-session; the user wants the drop handled deliberately and capture resumed.
Idea recorded in `docs/feature/audio-device-recovery/idea.md`.

### spoken-agent-replies — planned
**What it does now:** Not built. Agent replies are text only.
**Why it is there:** The user wants the agent's replies read aloud through the
headphones, so they can step away and listen. Idea recorded in
`docs/feature/spoken-agent-replies/idea.md`.

### utterance-batching — planned (next)
**What it does now:** Not built. Each completed utterance is sent to the agent
immediately, so a user who keeps talking gets an answer to the first part.
**Why it is there:** The user wants the agent to wait until they have finished
speaking, then send all utterances as one message and respond once. Idea recorded in
`docs/feature/utterance-batching/idea.md`.

### supervisor-worker-turns — planned
**What it does now:** Not built. One agent session handles one turn at a time; input
queues while the agent works, and only Ctrl+C interrupts.
**Why it is there:** The user wants to keep talking and get quick answers while longer
work runs in the background, then receive the results. Idea recorded in
`docs/feature/supervisor-worker-turns/idea.md`.

### image-attachments — planned
**What it does now:** Not built. The agent receives text only; images cannot be
attached.
**Why it is there:** The user wants to paste images into the chat and have the agent
see them, with a path fallback for backends without native image support. Idea
recorded in `docs/feature/image-attachments/idea.md`.

## Conflicts

Cross-feature conflicts that needed a decision, so the next request does not relitigate
them:

_(none yet)_
