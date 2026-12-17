using Sancho.Audio;

namespace Sancho.Speech;

// One stretch of transcribed speech. The times are TimeProvider timestamps on the frames' clock: StartedAt is when the speech started and
// EndedAt when it ended.
internal sealed record Utterance(Input Input, long StartedAt, long EndedAt, string Text);
