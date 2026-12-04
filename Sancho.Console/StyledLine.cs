namespace Sancho.Console;

/// <summary>One neutral display line: visible text plus an optional raw SGR prefix.</summary>
internal readonly record struct StyledLine(string Text, string? Ansi = null);
