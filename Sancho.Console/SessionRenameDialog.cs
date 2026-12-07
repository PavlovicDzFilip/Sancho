namespace Sancho.Console;

/// <summary>Editable name and validation state for renaming one current session.</summary>
internal sealed class SessionRenameDialog(string currentName)
{
    internal string CurrentName { get; } = currentName;
    internal string Buffer { get; private set; } = currentName;
    internal string? Error { get; private set; }

    internal void Insert(char character)
    {
        Buffer += character;
        Error = null;
    }

    internal void RemoveLastCharacter()
    {
        if (Buffer.Length > 0)
            Buffer = Buffer[..^1];
        Error = null;
    }

    internal bool TryValidate(IEnumerable<string> otherNames, out string name)
    {
        var candidate = Buffer.Trim();
        name = candidate;
        if (candidate.Length == 0)
        {
            Error = "Session name cannot be empty.";
            return false;
        }

        if (otherNames.Any(existing => string.Equals(existing, candidate, StringComparison.OrdinalIgnoreCase)))
        {
            Error = $"A session named '{candidate}' already exists.";
            return false;
        }

        Error = null;
        return true;
    }

    internal void SetError(string message) => Error = message;
}
