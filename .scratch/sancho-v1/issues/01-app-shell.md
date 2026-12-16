# 01 · App shell

Status: ready-for-agent
Blocked by: none

Running `sancho` opens the full layout, with placeholder panels and a complete help panel. Ctrl+Q quits, and so does Ctrl+C pressed twice.

## Read first

[spec.md](../spec.md): *Rules for every ticket*, *Layout*, *Shortcuts*, *Projects and packages*, *Startup and quit* (step 1), the `logs/` row under *`~/.sancho`*, and the Ctrl+C bullet under *Stopping and failures*.

## Build

- `Sancho.slnx`, `Sancho/` and `Sancho.Tests/` as *Projects and packages* describes, plus `scripts/install.ps1`.
- `SanchoHome`: the paths under `~/.sancho`. The root is passed in, so tests can use a temporary folder.
- The layout from *Layout*, with placeholder panels and the Queue hidden.
- `Shortcuts`: the whole *Shortcuts* table in one place, driving both key handling and the help panel. Shortcuts for features that come in later tickets are listed but do nothing yet.
- Ctrl+Q quits. Ticket 04 adds the question asked when an Agent is working.
- Ctrl+C, added after the first build. Each press shows `Press Ctrl+C again to quit` in the status line for 2 seconds, and a second press within that time quits, from dialogs too. Tickets 03 and 04 make it also stop Shell commands and Turns.
  - Measure the 2 seconds with `TimeProvider`, as *Modules* says, so a test can use `FakeTimeProvider`.
  - Terminal.Gui should deliver Ctrl+C as a key. If Ctrl+C ends Sancho instead, handle `Console.CancelKeyPress`: set `e.Cancel = true` and treat it as a Ctrl+C press.
- The single-instance check, and logging to `logs/sancho.log`, rolling over at 5 MB and keeping two files.

## Done when

- [x] A test checks that every Shortcut appears in the help panel text.
- [x] A test checks that a second single-instance lock with the same name is refused while the first is held.
- [x] `sancho` shows the layout filling the window, and resizing keeps the one-third / two-thirds split.
- [x] A second `sancho` prints `Sancho is already running.` and exits with code 1.
- [x] After `scripts/install.ps1`, `sancho` runs from a new terminal.
- [x] Running Sancho writes `~/.sancho/logs/sancho.log`.
- [x] A test checks that two Ctrl+C presses within 2 seconds quit, and that two presses 3 seconds apart don't.
- [x] Manual: in a real terminal, one Ctrl+C shows the hint and Sancho keeps running, and a quick second press quits.

## Comments

**2026-12-16, built (not committed yet).** Both automated boxes are ticked; the four manual boxes need someone at the keyboard. What later tickets should know:

- `global.json` makes `dotnet test` use Microsoft Testing Platform. On a .NET 10+ SDK, xunit.v3 4.x doesn't run without it.
- `Sancho.csproj` references System.Text.Json 11.0.1 directly. Terminal.Gui 2.6.0 brings in 11.0.0, which has two high-severity advisories, and with warnings as errors the restore fails. NAudio, sherpa-onnx and TimeProvider.Testing aren't referenced yet. The tickets that use them add them.
- Shortcuts are handled in `app.Keyboard.KeyDown`, and only while the main window is on top. Keys whose feature comes later are swallowed, so they don't reach the input line or Terminal.Gui's own bindings (Esc is its default quit key).
- Beyond the two boxes, tests cover the layout at 120×30 and 200×50; that typing reaches the input line, Esc doesn't quit and Ctrl+Q does; and that no key belongs to two Shortcuts.
- The UI tests set `DisableRealDriverIO=1`, Terminal.Gui's switch for test harnesses, in `Sancho.Tests/HeadlessTerminal.cs`. Without it, `dotnet test` run in a terminal draws Sancho on that terminal and reads its keys. The user approved this exception to the no-environment-variables rule on 2026-12-16, rather than dropping the two UI tests.
- When the log rolls over, Serilog writes `sancho_001.log`, then `sancho_002.log`. After the second roll-over `sancho.log` itself is deleted, and the newest log is the highest-numbered file.

**2026-12-16, manual checks.** The user ran the four manual checks, and all of them passed. Every box is ticked.

**2026-12-16, Ctrl+C added.** The user asked for Ctrl+C to stop the Selected Agent's current Turn, and for a double Ctrl+C to quit. The spec's *Shortcuts* and *Stopping and failures* describe both. The two new boxes cover this ticket's part: the Shortcut, the hint and quitting. Tickets 03 and 04 add the stopping.

**2026-12-16, Ctrl+C built (not committed yet).** The automated box is ticked; the manual box needs someone at the keyboard.

- Terminal.Gui delivers Ctrl+C as a key, so there is no `Console.CancelKeyPress` handler. *build-notes.md* has the probe.
- A second press quits by requesting a stop for every running session, because `RequestStop()` alone ends only the top one. A test covers quitting with a dialog open, and another covers the hint showing, going away after 2 seconds and coming back.
- The hint is cleared from `app.Iteration` rather than a timer, so nothing calls into Terminal.Gui from another thread.
- The test project now references Microsoft.Extensions.TimeProvider.Testing 11.1.0, with no NU19xx warnings.
- Checked in a real terminal with a scratch copy: its own lock name, a temp home, and the hint stretched to 10 seconds so the terminal tool could press twice in time. One Ctrl+C showed the hint and Sancho kept running; the second quit cleanly.

**2026-12-16, Ctrl+C manual check.** The user ran the manual Ctrl+C check in a real terminal, and it passed. All eight boxes are ticked.
