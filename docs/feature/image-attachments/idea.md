# Image attachments (idea only)

Status: **captured, not planned, not started.** No work until the user asks.

Idea as described by the user (2026-11-29):

- Paste images into the chat (e.g. into the input box) and have the agent see them.
  Some backends may support it; likely most do.

Getting the image in (terminal):

- **Clipboard read on a dedicated key** (e.g. Ctrl+P): Windows clipboard API, macOS
  `pbpaste`/`osascript`, Linux `wl-paste`/`xclip`; save to a temp file.
- **Paste a path / drag-drop:** many terminals paste the file path; detect an image
  path in the draft and attach it.
- Visible attachment chip in the input box; Esc removes it.

Getting it to the agent:

- **Native image content** where the backend supports it (stream-json/content blocks).
- **Path fallback:** save to a temp/project file and include the path; agents with
  filesystem tools can open it. Works almost everywhere.
- Per-backend capability map; native where possible, path otherwise.

Constraints / risks:

- Assistant modes only; notes and meeting do not need it.
- Explicit attach only (never automatic); size limits; temp-file cleanup.
- Clipboard behaviour varies by OS and terminal; cross-platform, offline.
