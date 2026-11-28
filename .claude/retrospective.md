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

_(none yet)_
