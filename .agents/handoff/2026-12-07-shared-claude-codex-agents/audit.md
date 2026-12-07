# Scoped Brooks Architecture Audit

## Scope

This audit covers the instruction and workflow-file graph for sharing Sancho's agent workflow between Claude Code and Codex. It does not evaluate product source modules, runtime behavior, or tool-specific settings.

## Existing shape

- Claude owns five role bodies under `.claude/agents/` and workflow references to `.claude/handoff/`, `.claude/feature-index.md`, `.claude/retrospective.md`, and `.claude/skills/`.
- `CLAUDE.md` and `AGENTS.md` are distinct discovery entry points; project guidance currently lives in `CLAUDE.md`.
- Codex has a native project guidance entry point (`AGENTS.md`) and supports project custom agents via `.codex/agents/*.toml`, but this checkout has no `.codex/agents/` directory yet.
- Skill content under `.claude/skills/` is primarily portable Markdown with some Claude discovery metadata; it also includes license and supporting guide files.
- The user-local Claude handoff area may contain ignored data and must not be copied, overwritten, or deleted as part of this migration.

## Dependency graph and findings

Current dependency direction is fragmented: Claude entry points lead to Claude role and workflow files, while Codex can load `AGENTS.md` but has no named role adapters. This creates parallel-maintenance risk and makes handoff/index updates tool-dependent.

Target direction is one-way: native Claude and Codex entry points/adapters reference canonical `.agents/` content. Canonical project guidance, role instructions, portable skills, handoff root, feature index, and retrospective must not depend on either tool's adapter directory. Tool-specific metadata remains at the discovery edge only.

## Structural risks

1. Relative references may resolve differently when a tool starts outside the repository root; adapters must state repository-relative paths and each role must resolve them from the repository root.
2. Claude skill discovery and Codex skill discovery use different directory conventions; thin discovery files must retain required frontmatter while linking to shared bodies and supporting guides.
3. Historical or ignored `.claude/handoff` data must remain untouched. Canonicalizing future handoffs must not require migrating local history.
4. Copying full role or skill bodies into adapters would recreate drift; validation should verify adapters are short and contain references, not duplicate editable instructions.

## Evidence limitations

This is a documentation/configuration graph audit. There is no production module graph to score, and no product code build is needed for the planned changes. Native syntax and reference validation are the appropriate evidence.
