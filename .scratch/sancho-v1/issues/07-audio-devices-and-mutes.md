# 07 · Audio devices, capture and mutes

Status: ready-for-agent
Blocked by: 04

You pick the microphone and the playback device and watch both inputs' levels move. F2 and F3 mute Me or Others per Agent.

This ticket only needs ticket 02's code, but it changes the same Agent list and status line as ticket 04, so it comes after 04.

## Read first

[spec.md](../spec.md): *Devices*, *Capture*, *Where Messages go*, the Agent list and status line bullets under *Panels*, the `config.json` row under *`~/.sancho`*, and *Threads*.

## Build

- Device listing and the device picker, saved in `config.json`. It opens with F4, and by itself at startup when needed, before the creation steps.
- WASAPI capture of the microphone for Me, and loopback capture of the playback device for Others. Both produce timestamped 16 kHz mono frames on one clock, with levels. A lost device is reported, and capture resumes when it returns.
- Capture runs only for the inputs some available Agent hears.
- F2 and F3 for the Selected Agent, with the state saved.
- On screen: the Me Muted and Meeting mode markers, and Me and Others with meters in the status line.

## Done when

- [ ] Tests with fake capture:
  - which inputs run as Agents mute, unmute, become Unavailable or are deleted;
  - the picker opens when a saved device is missing;
  - an old-format `config.json`, with `agent`, `model` and `microphonePriority` fields, loads with no devices chosen, so the picker opens.
- [ ] A test converts 48 kHz stereo samples to 16 kHz mono.
- [ ] Manual, on your own hardware:
  - the meters follow your voice and a video;
  - F2 and F3 change the markers and the status line;
  - unplugging the headset shows the lost device, and plugging it back in resumes capture.
