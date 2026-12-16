# Build the UI on Terminal.Gui v2

Sancho's screen, from the agent list, help, History, status line, Queue and input line to the creation, rename, confirmation and device dialogs, is built with Terminal.Gui v2. We chose it over Spectre.Console, whose input widgets don't work inside a live layout, and over a hand-written ANSI renderer. The old Sancho had a hand-written renderer, and its `Display` became one of the worst tangles in that code.
