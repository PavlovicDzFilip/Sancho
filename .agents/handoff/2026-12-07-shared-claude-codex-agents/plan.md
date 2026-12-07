# Shared Claude and Codex Agent Workflow Plan

## Summary

Create one canonical, tool-neutral source for Sancho's project guidance, five agent roles, portable workflow skills, and shared workflow records. Keep Claude Code and Codex native discovery files as small adapters that point to `.agents/`. Preserve tool-specific metadata and settings, and leave historical local handoffs untouched. This change is intended for its own PR.

The scoped architecture audit is recorded in [audit.md](audit.md).

## Components

| Component | Responsibility |
| --- | --- |
| Canonical project guidance | Hold the shared repository instructions in `.agents/project.md`, preserving current project guidance and making both entry points delegate to it. |
| Canonical role instructions | Hold the five tool-neutral role bodies in `.agents/roles/{orchestrator,product,architect,engineer,reviewer}.md`; preserve the existing sequential product → architect → plan review → engineer → code review workflow. |
| Native discovery adapters | Keep `AGENTS.md` and `CLAUDE.md` as short project entry points, Claude role files as metadata wrappers, and add Codex `.codex/agents/*.toml` wrappers with `developer_instructions` pointing to the matching canonical role. Do not duplicate role bodies. |
| Shared workflow records | Make `.agents/handoff/`, `.agents/feature-index.md`, and `.agents/retrospective.md` canonical. Update role and project instructions to write/read there; leave small compatibility pointers at old tracked Claude workflow paths where needed, while not touching ignored/local handoffs. |
| Portable skills | Make `.agents/skills/` canonical for the portable skill bodies, supporting guides, shared references, and license. Keep Claude discovery shims in `.claude/skills/` that retain required skill metadata and direct readers to the canonical files. |

## Boundaries and dependency direction

`.agents/` owns shared prose and workflow data. `AGENTS.md`, `CLAUDE.md`, `.claude/agents/`, `.claude/skills/`, and `.codex/agents/` are tool discovery surfaces and may contain only native metadata plus concise references to canonical files. There is no reverse dependency from shared content into a tool-specific adapter.

Keep `.claude/settings.json` and any Codex runtime settings tool-specific and unchanged. Do not include permission-mode, additional-argument, or product-code changes in this work.

## Data flow

A Claude or Codex session loads its native project entry point, which directs it to `.agents/project.md`. When the coordinator assigns a named role, the tool-specific role adapter directs the agent to `.agents/roles/<role>.md`. Both tools read/write new task records under `.agents/handoff/` and consult the same feature index, retrospective, and skill content. Claude skill discovery shims resolve to `.agents/skills/` bodies; Codex discovers those bodies at its native project skill path.

## Interactions

- Claude retains its supported frontmatter metadata for each role and skill; the body delegates to the canonical shared file.
- Codex role TOML uses supported fields (`name`, `description`, `developer_instructions`) and directs the agent to read the canonical Markdown role file. Do not point `config_file` at Markdown; it is not a role-instructions field.
- Both project entry points resolve shared guidance relative to the repository root.
- Compatibility pointers may preserve discoverability at former tracked paths, but no second editable copy of shared text is retained.
- Existing ignored/local handoff files and tool settings remain in place and are not staged into the PR.

## Test plan

1. Parse all new/updated Codex agent TOML files with a TOML parser and verify each role name maps to one canonical role file.
2. Validate Claude role and skill frontmatter and check every reference from `AGENTS.md`, `CLAUDE.md`, and native adapters resolves.
3. Search the adapters for duplicated role/skill bodies; confirm shared instructions appear only in `.agents/`.
4. Confirm new workflow references consistently use `.agents/handoff`, `.agents/feature-index.md`, and `.agents/retrospective.md`, while old local/ignored handoff data is untouched.
5. No product build or runtime tests are required because no product code changes are planned.

## Risks and rollback

The main risk is a discovery-format mismatch or broken relative path in one tool, causing that tool to miss the shared content. Validate both native formats and references before merging. Claude and Codex may expose different skill-selection affordances; keep each discovery shim native while linking to the same body. A rollback can restore the prior entry-point and workflow files from version control; do not delete any historical ignored/local handoff data during either migration or rollback.

## ADR

**Decision:** `.agents/` is the canonical home for cross-tool project guidance, roles, portable skills, handoffs, feature index, and retrospective. Native Claude/Codex files are adapters only.

**Reason:** The user asked both tools to point to the same files, including handoffs and related workflow files. A canonical directory removes parallel editable copies while preserving each tool's discovery and metadata requirements.

**Consequences:** Future shared role/workflow edits belong in `.agents/`; changes to tool-specific metadata remain in each tool's adapter/settings files. New handoffs use `.agents/handoff/`; local historical handoffs are preserved in place.
