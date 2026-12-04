namespace Sancho.Console;

/// <summary>
/// The protected suffix of a line that folds to exactly one row. Presence means
/// "fold to one row"; the tail carries the count/failure marker that trimming
/// must never cut.
/// </summary>
internal sealed record FoldHint(string Tail);

/// <summary>One neutral display line: visible text, an optional raw SGR prefix, and an optional one-row fold hint.</summary>
internal readonly record struct StyledLine(string Text, string? Ansi = null, FoldHint? Hint = null);
