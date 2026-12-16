# 02 · Agents

Status: ready-for-agent
Blocked by: 01

You can create, select, rename and delete Agents, and they come back after a restart. Nothing talks to them yet.

## Read first

[spec.md](../spec.md): all of *Agents*, the first paragraph of *Discovery and launching*, the permission tables under *Claude Code*, *Codex* and *Cursor Agent*, the `agents.json` row under *`~/.sancho`*, and *Modules*.

## Build

- `IProvider` with its name, its permission options (label, explanation, flag) and `IsInstalled()`, plus one adapter per Provider. Tickets 04 to 06 add running Turns.
- `AgentStore` for `agents.json`, and `AgentList` with create, select, rename, delete and save.
- The creation steps as a dialog. On first start, with no Agents, they open by themselves.
- Agent list rows showing name and Provider. Tickets 04 and 07 add the other markers.
- Ctrl+↑ / Ctrl+↓, Ctrl+R and Ctrl+Delete.
- Unavailable Agents at startup.

## Done when

- [ ] Tests cover:
  - an `agents.json` round trip;
  - naming (`Sancho`, then `Sancho 2`);
  - Unavailable for a missing directory and for a missing Provider;
  - skipping the Provider step when only one Provider is installed;
  - deleting an Agent deletes its History file.
- [ ] Manual: create two Agents in different folders, rename one, and delete the other after the question. After a restart, the remaining Agent comes back with its new name.
- [ ] Manual: create an Agent in a temporary folder, delete the folder, and restart. The Agent's row is red, showing `Directory not found: <path>`.
- [ ] Manual: a double Ctrl+C quits Sancho while the creation steps are open.
