namespace Sancho.Console;

internal sealed record FoldHint(string Tail);

internal readonly record struct StyledLine(string Text, string? Ansi = null, FoldHint? Hint = null);