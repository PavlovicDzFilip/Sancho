# Shared Claude and Codex Agent Workflow
2026-12-07 · shared-claude-codex-agents

## Problem
Sancho's role prompts and coordination workflow are Claude-specific. Codex has a separate project-instructions entry point and its own custom-agent format, so the role rules, feature knowledge and handoffs can diverge or remain invisible across tools.

## Goal
Claude and Codex can use the same canonical project and role instructions, and can continue tasks using the same feature index, handoff records and workflow notes. Each tool may retain a small native entry point for metadata and discovery, but those entry points must lead to the shared content rather than duplicate it.

## Non-goals
- Change the Sancho product, agent workflow decisions, role responsibilities or feature behavior.
- Remove tool-specific metadata, local settings or capabilities that have no shared equivalent.
- Delete historical local handoffs or require old ignored artifacts to be committed.

## Prior art and conflicts
- `.claude/agents/` contains the orchestrator, product, architect, engineer and reviewer roles. The orchestrator currently points to `.claude/handoff/`, `.claude/feature-index.md` and `.claude/retrospective.md`.
- `AGENTS.md` and `CLAUDE.md` are separate project-instruction entry points. Codex discovers `AGENTS.md`; Claude Code discovers `CLAUDE.md`. Their shared project rules must have one maintainable source while keeping each tool's entry point usable.
- `.claude/skills/` provides portable workflow instructions plus Claude-specific setup. Codex project skills use the `.agents/skills/` discovery path, while Claude discovers `.claude/skills/`. Keep tool-specific discovery shims where required and share the underlying portable skill content.
- User decision: both tools should “point to the same files (also the handoff and such).” This replaces the current Claude-only paths as the canonical location for future shared workflow artifacts; tool-specific configuration remains local to its tool.

## User-visible behaviour
Starting a Sancho coding task through Claude or Codex exposes the same five named roles and directs them to the same role text. Both tools create and read task handoffs, the feature index and workflow notes from one shared repository location. Claude and Codex retain native metadata/configuration files that reference this shared content.

## Acceptance criteria
1. The five existing roles are available to both Claude and Codex, with one canonical instruction body per role and only tool-specific adapter metadata outside it.
2. Both tools resolve the same project-wide guidance and shared role instructions; there are no independently editable copies of those contents.
3. New task specs, clarifications, plans, reviews and change logs use one shared handoff root. The orchestrator, product and retrospective instructions agree on that root.
4. Both tools discover the same feature index and retrospective/workflow knowledge; an update in one tool is visible to the other without copying files.
5. Claude's existing role metadata and Codex's supported custom-agent metadata remain valid, and tool-specific settings are preserved.
6. Existing user-local handoff files are not deleted or overwritten. Existing repository history remains accessible, and new handoffs use the canonical shared path.
7. Validate native role/config files and all referenced paths for both tools; build or test checks are limited to what these documentation/configuration changes require.

## Constraints
Use cross-platform relative paths. Preserve the repo's project instructions and existing sequential product → architect → plan review → engineer → code review workflow. Do not copy secrets, credentials or ignored local work artifacts into the PR.

## Open questions
None. Assumption: project-scoped Codex custom roles are for Codex CLI/TUI, with root project guidance also available to Codex sessions that only load `AGENTS.md`; if a Codex surface does not support named roles, its entry point must still direct the coordinator to the shared role files.
