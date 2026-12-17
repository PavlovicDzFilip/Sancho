using Sancho.Audio;

namespace Sancho.Speech;

// Speech recognition and voice activity: the sherpa-onnx adapter, and a fake in the tests. Detect and Reset are called on one thread at a
// time, Transcribe on another.
internal interface ISpeechRecognizer : IDisposable
{
    // Feeds the input's next frame to its voice activity detection and returns the change the frame revealed, if any.
    SpeechChange? Detect(Input input, AudioFrame frame);

    // Forgets the input's voice activity, as when its capture stops.
    void Reset(Input input);

    // Decodes 16 kHz mono audio, at most 28 seconds of it.
    string Transcribe(float[] samples);
}
