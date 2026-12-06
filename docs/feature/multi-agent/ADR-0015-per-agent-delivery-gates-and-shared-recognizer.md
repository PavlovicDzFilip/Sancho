# ADR-0015: Per-agent delivery gates and a shared recognizer

**Status:** Accepted
**Date:** 2026-12-05

## Context

Running one Sancho process per project duplicates audio capture and model memory. A single process needs independent agent sessions, workspaces, mute state, and failure handling while every subscribed agent receives the same physical capture.

## Decision

- A central `agents.json` roster defines restored agent workspaces. The entry name is the stable workspace identity; its directory is only the working directory. Session resume uses the backend thread id. Shared directories are valid; each unpinned entry claims the newest unclaimed session in roster order.
- Sancho captures each physical stream once and fans chunks into bounded per-agent buffers. A mute gate is applied to each copy before VAD, so muting closes that agent's current utterance while other agents continue receiving audio.
- Each agent stream has independent VAD state. Streams share one offline recognizer and serialize decode calls through its lock.
- Graceful completion flushes a final pending utterance. Failure aborts that stream, discards buffered audio, and skips its final decode; other agents continue.
- Transcription events carry the agent identity and stream kind to the orchestrator. Audio source status is reported through `IAudioStatusSink`; capture adapters do not depend on the display.
- Per-agent speech queues cap at 100 items and drop the oldest speech on overflow. Typed input and slash commands are never dropped.
- Interactive runs always show the Agents/Help sidebar split. An empty roster starts with no workspaces and offers `+ New Agent`; activating it creates a launch-directory workspace with the resolved run backend/mode, then atomically persists the ordered roster. Runtime-created workspaces join the same capture fan-out, shared recognizer, routing and shutdown lifetimes.
- Redirected runs without a configured roster retain the implicit single-agent workspace and plain output contract. Redirected output labels multiple agents and deduplicates status independently per agent.

## Consequences

One capture stack and one model set serve the roster. Decode time and lock wait can grow with the number of active agent streams; the diagnostic harness reports the N=1/2/3 measurements. A stream failure is isolated, while shutdown completes the remaining streams gracefully.

This decision supersedes capture-boundary mute behavior in ADR-0007 and ADR-0012 for roster and single-agent runs. It extends ADR-0008 interrupt routing, ADR-0009 workspace rendering, ADR-0010 fold caches, ADR-0011 typed input, and ADR-0014 typed commands to per-agent state.
