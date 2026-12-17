using System.Text.Json.Serialization;

namespace Sancho.History;

internal sealed record Message(MessageLabel Label, string Text)
{
    // How History, the Queue and a Turn's text show a Message.
    [JsonIgnore]
    public string LabelledText => $"{LabelText}: {Text.ReplaceLineEndings(" ")}";

    private string LabelText => Label switch
    {
        MessageLabel.Me => "Me",
        MessageLabel.Others => "Others",
        MessageLabel.Typed => "Me (typed)",
        _ => throw new ArgumentOutOfRangeException(nameof(Label)),
    };
}
