# Multi-Agent Control

Status: **proposed**

## Problem
Today a single Sancho session talks to a single agent: one working directory,
one agent backend, one session. A user working across several projects or
tasks has to stop and restart, or lose their place, to switch between them.
There is no way to keep several independent agent conversations alive at once
and move between them.

## Proposed direction
One Sancho can own multiple independent agent instances running in the
background, each with its own configuration — for example a different working
directory and its own session. The user selects which instance they are
currently talking to from the sidebar, which lists all running instances.

- Instances can be added, removed and renamed at runtime.
- Each instance keeps its own working directory, session and conversation
  state, independent of the others.
- The sidebar is the place that shows the instances and where the user switches
  between them.
- The two-pane sidebar was designed with this in mind, so the workspace is the
  natural home for the instance list.

This is an already-discussed direction: the feature stack called it
multi-instance agents / runtime instance management.

## Considerations
- Switching instances should not disturb the background instances; their work
  and conversations continue while another is selected.
- Open question: what to show in the transcript pane when switching — only the
  selected instance's conversation, or a merged view with clear per-instance
  labels.
- Open question: how an instance's lifecycle is tied to Sancho — whether all
  instances end when Sancho exits, or whether some can be resumed later.
- Naming, renaming and removal need to stay unambiguous when several instances
  share a working directory or agent backend.

