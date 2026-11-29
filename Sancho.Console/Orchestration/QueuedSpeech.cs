namespace Sancho.Console.Orchestration;

/// <summary>
/// One pending spoken line and the speaker it came from. <see cref="FromMic"/>
/// is <c>true</c> for the microphone (<c>Me</c>) and <c>false</c> for the
/// system output (<c>Others</c>); the single-stream modes are always <c>Me</c>.
/// <see cref="Sequence"/> is the funnel's arrival order, so the held and queued
/// views stay ordered across the hold→queue handoff.
/// </summary>
internal readonly record struct QueuedSpeech(string Text, bool FromMic, long Sequence);
