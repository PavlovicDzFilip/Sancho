# Retrospective

A running retrospective of how the team works: observations drawn from completed
`changes.md` logs, each turned into a concrete proposal. Nothing here is applied
automatically — an entry is a proposal until a human marks it approved.

The retrospective agent reads accumulated `changes.md` files and adds entries. It
looks for repeatable signals across tasks, not single incidents:

- the same correction from the user more than once
- the same thing changed twice or reverted
- guidance given and then ignored downstream
- a change that contradicted the feature index
- a recurring review finding or rejected approach

## Entry format

```markdown
### R-1 — <short title>
- **Observed:** <what happened; task/slug and the changes.md entry it came from>
- **Why:** <the reason it happened — process gap, unclear rule, missing check>
- **Proposal:** <concrete change: which agent file or section, what to add or alter>
- **Targets:** product | architect | reviewer | engineer | orchestrator | skill
- **Evidence:** n=1 observation | repeated across <n> tasks
- **Status:** proposed | approved | rejected | superseded
```

An entry stays `proposed` until a human approves it; only then is the target agent
edited, and the change is made through that agent's owner like any other edit.

## Entries

### R-1 — cross-cutting concerns threaded into every audio adapter
- **Observed:** F1 (meeting-others-display) added the level-tracker update to each
  capture source (`MicrophoneAudioSource`, `LoopbackAudioSource`, `FfmpegAudioSource`)
  and passed the monitor through the factory, instead of observing at the shared
  writer seam. Code review passed it.
- **Why:** no rule told the architect or reviewer to prefer a decorator, so the
  anti-pattern looked like a normal per-source change.
- **Proposal:** generalize beyond this instance to **responsibility placement** — a
  responsibility lives where it changes for its own reason (reason to change, one
  reason many places, locality, ownership, dependency direction) — and add it to the
  architect's design rules and the reviewer's checklist, design checks and both modes
  (applied 2026-11-29). The earlier narrow "cross-cutting concerns" item is replaced.
- **Targets:** architect (applied); reviewer (applied).
- **Evidence:** n=1 observation (F1), one instance of a general class.
- **Status:** approved (architect + reviewer).

### R-3 — a concern was centralized at the wrong seam
- **Observed:** F4's mute was moved from the capture adapters to a `ChannelWriter`
  (`MuteGatedWriter`) because that was a shared boundary. The user wants it at the
  audio source: mute is a capture policy, so gating at the publish/writer boundary
  moved the responsibility downstream instead of centralizing it.
- **Why:** the rule said "apply at a shared boundary" but did not require the boundary
  to own the concern's stage. Any shared seam looked acceptable.
- **Proposal:** add "apply the concern at the seam that owns it" — input/capture,
  transform, output/observation, lifecycle — to the architect and reviewer rules
  (applied 2026-11-29).
- **Targets:** architect (applied); reviewer (applied).
- **Evidence:** n=1 observation (F4).
- **Status:** approved (architect + reviewer).

### R-4 — a decoration was implemented by hand instead of as a decorator
- **Observed:** F4's mute was written into both capture adapters and threaded
  through the factory/caller, then re-homed to a writer. Mute is orthogonal to
  capture — a decoration — and should have been one `IAudioSource` decorator from
  the start.
- **Why:** no rule named "decoration" and asked the two questions that make it
  obvious: can it be switched on/off around the component, and can it be built
  without editing the component or its caller?
- **Proposal:** add "decorations belong in a decorator" to the architect and reviewer
  rules. Five wordings were tested against F4's original inline mute; all five
  identified it and prescribed the audio-source decorator (applied 2026-11-29).
- **Targets:** architect (applied); reviewer (applied).
- **Evidence:** n=1 observation (F4); 5/5 rule-wordings caught it.
- **Status:** approved (architect + reviewer).

### R-5 — a coordinator accumulated mechanism; no rule caught the growth
- **Observed:** F3 and F4 added raw key handling (Ctrl+C, F2) to
  `Orchestrator.HandleKey`. F3's plan review even recorded "Orchestrator breadth —
  held". The user wants key handling in a separate class: the coordinator should
  handle commands, not know how they arrive.
- **Why:** the placement rules fire on new components and cross-file duplication;
  nothing checked a class's *total* responsibility, and "follow existing patterns"
  defended the growth.
- **Proposal:** add "no class growth by accident" (state the one-sentence
  responsibility; a new kind is a split even if pre-existing) and "mechanism vs
  policy" (coordinators consume semantic commands; adapters own `ConsoleKey`/
  `ReadKey`/I/O) to the architect and reviewer (applied 2026-11-29).
- **Targets:** architect (applied); reviewer (applied).
- **Evidence:** n=2 observations (F3, F4).
- **Status:** approved (architect + reviewer).
