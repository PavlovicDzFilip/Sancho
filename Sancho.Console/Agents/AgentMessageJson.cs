using System.Text;
using System.Text.Json;

namespace Sancho.Console.Agents;

internal static class AgentMessageJson
{
    internal static string ExtractText(JsonElement message)
    {
        if (!message.TryGetProperty("content", out var content))
            return "";

        if (content.ValueKind == JsonValueKind.String)
            return content.GetString() ?? "";

        if (content.ValueKind != JsonValueKind.Array)
            return "";

        var text = new StringBuilder();
        foreach (var block in content.EnumerateArray())
        {
            if (block.TryGetProperty("type", out var type)
                && type.GetString() is "text" or "input_text" or "output_text"
                && block.TryGetProperty("text", out var value)
                && value.ValueKind == JsonValueKind.String)
            {
                if (text.Length > 0)
                    text.Append(' ');
                text.Append(value.GetString());
            }
        }

        return text.ToString();
    }
}