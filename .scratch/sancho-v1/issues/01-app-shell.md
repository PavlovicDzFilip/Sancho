# 01 · App shell

Status: ready-for-agent
Blocked by: none

Running `sancho` opens the full layout, with placeholder panels and a complete help panel. Ctrl+Q quits.

## Read first

[spec.md](../spec.md): *Rules for every ticket*, *Layout*, *Shortcuts*, *Projects and packages*, *Startup and quit* (step 1), and the `logs/` row under *`~/.sancho`*.

## Build

- `Sancho.slnx`, `Sancho/` and `Sancho.Tests/` as *Projects and packages* describes, plus `scripts/install.ps1`.
- `SanchoHome`: the paths under `~/.sancho`. The root is passed in, so tests can use a temporary folder.
- The layout from *Layout*, with placeholder panels and the Queue hidden.
- `Shortcuts`: the whole *Shortcuts* table in one place, driving both key handling and the help panel. Shortcuts for features that come in later tickets are listed but do nothing yet.
- Ctrl+Q quits. Ticket 04 adds the question asked when an Agent is working.
- The single-instance check, and logging to `logs/sancho.log`, rolling over at 5 MB and keeping two files.

## Done when

- [ ] A test checks that every Shortcut appears in the help panel text.
- [ ] A test checks that a second single-instance lock with the same name is refused while the first is held.
- [ ] `sancho` shows the layout filling the window, and resizing keeps the one-third / two-thirds split.
- [ ] A second `sancho` prints `Sancho is already running.` and exits with code 1.
- [ ] After `scripts/install.ps1`, `sancho` runs from a new terminal.
- [ ] Running Sancho writes `~/.sancho/logs/sancho.log`.
