namespace Sancho.Speech;

// A change in an input's voice activity, found in one frame. Timestamp is on the frames' clock (TimeProvider timestamps) and says when
// the speech started or ended, which can be before the frame that revealed it.
internal readonly record struct SpeechChange(bool Started, long Timestamp);
